using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Infrastructure.Cdn;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class CdnTests(TestDatabase test)
{
    private readonly CdnRepository _files = new(test.ConfigurationWith(("Storage:R2:BucketName", "test-bucket")));
    private readonly CdnObjectDeletionQueue _queue = new(test.ConfigurationWith(("Storage:R2:BucketName", "test-bucket")));

    [Fact]
    public async Task File_is_saved_listed_and_deleted_by_those_who_may()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        Assert.True(await _files.HasProductAccessAsync(product.Id, member));
        var id = await UploadAsync(product, member, entityId: 7);
        await UploadAsync(product, member, module: "chat");

        var listed = Assert.Single(await _files.GetFilesAsync(product.Id, "general", 7));
        Assert.Equal((id, "çizim.png", 12L, "Ada Lovelace", $"/api/cdn/file/{id}"), (listed.id, listed.originalName, listed.fileSize, listed.uploaderName, listed.url));
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d$", listed.uploadDate);
        Assert.Equal(2, (await _files.GetFilesAsync(product.Id, null, null)).Count);

        var file = (await _files.GetFileForDownloadAsync(id))!;
        var other = await test.Data.NewMemberAsync(product.Id);
        Assert.True(await _files.CanDeleteFileAsync(file, member));
        Assert.True(await _files.CanDeleteFileAsync(file, product.OwnerUserId));
        foreach (var module in new[] { "general", "chat", "customer-tickets" })
            Assert.False(await _files.CanDeleteFileAsync(new CdnStoredFile { ProductId = product.Id, Module = module, EntityId = 1, UploadedBy = member }, other));

        await _files.SoftDeleteFileAsync(id, product.Id, member);
        Assert.Null(await _files.GetFileForDownloadAsync(id));
        await _files.SoftDeleteFileAsync(id, product.Id, member); // a repeat does nothing
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.CdnObjectDeletionJobs WHERE FileId=@id", new { id }));
    }

    [Fact]
    public async Task Parallel_repeats_of_an_upload_store_it_once()
    {
        var product = await test.Data.ProductAsync();
        var request = Guid.NewGuid();
        var saves = 0;
        var ids = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _files.InsertFileAtomicallyAsync(File(product, product.OwnerUserId, request),
            _ =>
            {
                Interlocked.Increment(ref saves);
                return Task.FromResult("local/a.png");
            })));
        Assert.Single(ids.Distinct());
        Assert.Equal(1, saves);

        var changed = File(product, product.OwnerUserId, request);
        changed.FileSize = 13;
        await Assert.ThrowsAnyAsync<Exception>(() => _files.InsertFileAtomicallyAsync(changed, _ => Task.FromResult("local/b.png")));
        await _files.SoftDeleteFileAsync(ids[0], product.Id, product.OwnerUserId);
        await Assert.ThrowsAnyAsync<Exception>(() => _files.InsertFileAtomicallyAsync(File(product, product.OwnerUserId, request), _ => Task.FromResult("local/c.png")));
    }

    [Fact]
    public async Task Deleting_files_of_one_object_in_parallel_queues_one_job()
    {
        var product = await test.Data.ProductAsync();
        var reference = Reference(product);
        var ids = new List<int>();
        for (var i = 0; i < 6; i++)
            ids.Add(await UploadAsync(product, product.OwnerUserId, reference: reference));
        await Task.WhenAll(ids.Select(id => _files.SoftDeleteFileAsync(id, product.Id, product.OwnerUserId)));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.CdnObjectDeletionJobs
            WHERE ObjectReference=@reference AND AccountId=@AccountId
            """, new { reference, product.AccountId }));
    }

    [Fact]
    public async Task Parallel_workers_never_claim_the_same_job()
    {
        await ClearQueueAsync();
        var product = await test.Data.ProductAsync();
        for (var i = 0; i < 24; i++)
            await DeletedFileAsync(product);
        var jobs = (await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            var mine = new List<CdnObjectDeletionJob>();
            while (await ClaimAsync() is { } job)
                mine.Add(job);
            return mine;
        }))).SelectMany(mine => mine).ToList();
        Assert.Equal((24, 24), (jobs.Count, jobs.Select(job => job.JobId).Distinct().Count()));
        Assert.All(jobs, job => Assert.Equal(1, job.AttemptCount));
    }

    [Fact]
    public async Task Claiming_passes_over_a_job_that_another_transaction_holds()
    {
        await ClearQueueAsync();
        var product = await test.Data.ProductAsync();
        var held = await DeletedFileAsync(product);
        var free = await DeletedFileAsync(product);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.CdnObjectDeletionJobs SET LastErrorCode=NULL WHERE FileId=@held", new { held }, transaction);
        Assert.Equal(free, (await ClaimAsync().WaitAsync(TimeSpan.FromSeconds(4)))!.FileId);
        Assert.Null(await ClaimAsync().WaitAsync(TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public async Task Expired_lease_is_taken_over_and_the_old_worker_can_no_longer_finish()
    {
        await ClearQueueAsync();
        var fileId = await DeletedFileAsync(await test.Data.ProductAsync());
        var first = (await ClaimAsync())!;
        Assert.Null(await ClaimAsync());
        var lease = await JobAsync<DateTime>("LeaseUntilUtc");
        Assert.InRange((lease - DateTime.UtcNow).TotalSeconds, 100, 121);

        await test.Data.ExecuteAsync("UPDATE dbo.CdnObjectDeletionJobs SET LeaseUntilUtc=@past WHERE FileId=@fileId", new { fileId, past = DateTime.UtcNow.AddSeconds(-1) });
        var second = (await ClaimAsync())!;
        Assert.Equal((first.JobId, 2), (second.JobId, second.AttemptCount));
        Assert.NotEqual(first.LeaseId, second.LeaseId);
        Assert.Equal("LeaseExpired", await AttemptAsync(1));
        await _queue.CompleteAsync(first, default);
        Assert.Equal("Processing", await JobAsync<string>("Status"));

        await _queue.RetryAsync(second, "timeout", TimeSpan.FromMinutes(5), 5, default);
        Assert.Equal(("Retry", "Retry"), (await JobAsync<string>("Status"), await AttemptAsync(2)));
        Assert.InRange((await JobAsync<DateTime>("NextAttemptAtUtc") - DateTime.UtcNow).TotalSeconds, 280, 301);
        Assert.Null(await ClaimAsync());
        await test.Data.ExecuteAsync("UPDATE dbo.CdnObjectDeletionJobs SET NextAttemptAtUtc=@past WHERE FileId=@fileId", new { fileId, past = DateTime.UtcNow.AddSeconds(-1) });
        await _queue.RetryAsync((await ClaimAsync())!, "timeout", TimeSpan.FromMinutes(5), 3, default);
        Assert.Equal("Failed", await JobAsync<string>("Status"));

        Task<T?> JobAsync<T>(string column) => test.Data.ScalarAsync<T>($"SELECT {column} FROM dbo.CdnObjectDeletionJobs WHERE FileId=@fileId", new { fileId });
        Task<string?> AttemptAsync(int number) => test.Data.ScalarAsync<string>("""
            SELECT Outcome
            FROM dbo.CdnObjectDeletionAttempts
            WHERE JobId=@JobId AND AttemptNumber=@number
            """, new { first.JobId, number });
    }

    [Fact]
    public async Task Object_is_removed_only_when_nothing_needs_it_any_more()
    {
        await ClearQueueAsync();
        var product = await test.Data.ProductAsync();
        await DeletedFileAsync(product);
        var job = (await ClaimAsync())!;
        Assert.Equal(CdnDeletionPreflight.Ready, await InspectAsync());

        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.PrivateStorageMigration (RunId, Area, EntityId, OriginalReference, NewReference, ContentSha256, FileSize)
            VALUES (@JobId, 'cdn', '1', 'old', @ObjectReference, @hash, 1)
            """,
            new { job.JobId, job.ObjectReference, hash = new string('a', 64) });
        Assert.Equal(CdnDeletionPreflight.MigrationReference, await InspectAsync());
        var other = await UploadAsync(product, product.OwnerUserId, reference: job.ObjectReference);
        Assert.Equal(CdnDeletionPreflight.ActiveReference, await InspectAsync());
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.CdnObjectDeletionLegalHolds (HoldId, ProductId, AccountId, ObjectReference, ReasonReference, CreatedBy)
            VALUES (@JobId, @ProductId, @AccountId, @ObjectReference, 'x', 1)
            """, job);
        Assert.Equal(CdnDeletionPreflight.LegalHold, await InspectAsync());
        await test.Data.ExecuteAsync("UPDATE dbo.CdnObjectDeletionLegalHolds SET ReleasedAtUtc=SYSUTCDATETIME() WHERE HoldId=@JobId", job);
        await test.Data.ExecuteAsync("UPDATE dbo.Products SET AccountId=NULL WHERE ID=@Id", product);
        Assert.Equal(CdnDeletionPreflight.TargetChanged, await InspectAsync());
        job.AccountId = null;
        Assert.Equal(CdnDeletionPreflight.ActiveReference, await InspectAsync());

        await _queue.BlockAsync(job, "active_reference", default);
        await _files.SoftDeleteFileAsync(other, product.Id, product.OwnerUserId);
        await _queue.CompleteAsync((await ClaimAsync())!, default);
        Assert.Equal("Blocked,Completed", string.Join(",", await StatusesAsync()));

        Task<CdnDeletionPreflight> InspectAsync() => _queue.InspectAsync(job, default);
        async Task<IEnumerable<string>> StatusesAsync()
        {
            await using var connection = await test.OpenAsync();
            return await connection.QueryAsync<string>("SELECT Status FROM dbo.CdnObjectDeletionJobs WHERE ProductId=@Id ORDER BY Status", product);
        }
    }

    [Fact]
    public async Task Recovery_removes_only_old_uploads_without_a_row()
    {
        var product = await test.Data.ProductAsync();
        var root = Directory.CreateTempSubdirectory("taskrite-test-");
        try
        {
            var folder = root.CreateSubdirectory($"uploads/general/{product.Id}");
            var names = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid().ToString("N") + ".png").ToArray();
            foreach (var name in names)
            {
                await System.IO.File.WriteAllTextAsync(Path.Combine(folder.FullName, name), "x");
                System.IO.File.SetLastWriteTimeUtc(Path.Combine(folder.FullName, name), DateTime.UtcNow.AddDays(-3));
                System.IO.File.SetCreationTimeUtc(Path.Combine(folder.FullName, name), DateTime.UtcNow.AddDays(-3));
            }
            await UploadAsync(product, product.OwnerUserId, reference: $"general/{product.Id}/{names[0]}");
            var trash = await UploadAsync(product, product.OwnerUserId, reference: $"general/{product.Id}/{names[1]}");
            await test.Data.ExecuteAsync("UPDATE dbo.CDN_Files SET Is_Deleted=1, Deleted_At=@old WHERE ID=@trash", new { trash, old = DateTime.UtcNow.AddDays(-31) });
            await test.Data.ExecuteAsync("""
                INSERT INTO dbo.PrivateStorageMigration (RunId, Area, EntityId, OriginalReference, NewReference, ContentSha256, FileSize)
                VALUES (@run, 'cdn', '1', @original, 'r2:x', @hash, 1)
                """,
                new { run = Guid.NewGuid(), original = $"general/{product.Id}/{names[2]}", hash = new string('a', 64) });

            var recovery = new CdnUploadRecovery(test.ConfigurationWith(("FileStorage:RootPath", root.FullName)), new TestEnvironment(), NullLogger<CdnUploadRecovery>.Instance);
            Assert.Equal(2, await recovery.ReconcileAsync());
            Assert.Equal([names[0], names[2]], folder.GetFiles().Select(file => file.Name).OrderBy(name => Array.IndexOf(names, name)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Enterprise")]
    [InlineData("SaaS")]
    public async Task Private_images_are_shown_only_to_people_of_the_product(string mode)
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        await test.Data.ExecuteAsync("INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@AccountId, @member, 'member')", new { product.AccountId, member });
        var outsider = await test.Data.UserAsync();
        var path = $"/uploads/avatars/{Guid.NewGuid():N}.png";
        await test.Data.ExecuteAsync("UPDATE dbo.User_Profiles SET AvatarUrl=@path WHERE User_ID=@member", new { path, member });
        await test.Data.ExecuteAsync("UPDATE dbo.Products SET ProductImageUrl='logo.png' WHERE ID=@Id", product);

        var images = new PrivateImageRepository(test.ConfigurationWith(("Deployment:Mode", mode)));
        Assert.NotNull(await images.ProductLogoAsync(product.Id, member, default));
        Assert.Null(await images.ProductLogoAsync(product.Id, outsider, default));
        var local = await images.AvatarAsync(path, product.OwnerUserId, default);
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.PrivateAvatarObjects (PublicPath, UserId, StorageReference)
            VALUES (@path, @member, 'r2:avatar')
            """, new { path, member });
        Assert.NotEqual(local, await images.AvatarAsync(path, product.OwnerUserId, default));
        Assert.Null(await images.AvatarAsync(path, outsider, default));
    }

    private Task<CdnObjectDeletionJob?> ClaimAsync() => _queue.ClaimNextAsync(TimeSpan.FromMinutes(2), default);

    private Task ClearQueueAsync() => test.Data.ExecuteAsync("UPDATE dbo.CdnObjectDeletionJobs SET Status='Completed' WHERE Status IN ('Pending','Processing','Retry')");

    private async Task<int> DeletedFileAsync(TestProduct product)
    {
        var id = await UploadAsync(product, product.OwnerUserId, reference: Reference(product));
        await _files.SoftDeleteFileAsync(id, product.Id, product.OwnerUserId);
        return id;
    }

    private async Task<int> UploadAsync(TestProduct product, int userId, string module = "general", int? entityId = null, string reference = "local/x.png")
    {
        var file = File(product, userId, null);
        file.Module = module;
        file.EntityId = entityId;
        return await _files.InsertFileAtomicallyAsync(file, _ => Task.FromResult(reference));
    }

    private static string Reference(TestProduct product) => $"r2:v1/cdn/general/{product.Id}/{Guid.NewGuid():N}.png";

    private static CdnStoredFile File(TestProduct product, int userId, Guid? request) => new()
    {
        ProductId = product.Id,
        UploadedBy = userId,
        Module = "general",
        OriginalName = "çizim.png",
        StoredName = "x.png",
        MimeType = "image/png",
        FileSize = 12,
        UploadRequestId = request
    };
}
