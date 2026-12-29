using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Cdn;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "Security")]
public sealed class CdnDeletionOutboxIntegrationTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    private IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = sql.ConnectionString,
        ["Deployment:Mode"] = "SaaS",
        ["Storage:R2:BucketName"] = "fixture-private-bucket"
    }).Build();

    [Fact]
    public async Task R2_soft_delete_and_outbox_are_atomic_and_worker_preflight_honors_hold()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var connection = await sql.OpenConnectionAsync();
        var repo = new CdnRepository(Config());
        var fileId = await Insert(tenant.ProductAId, tenant.ManagerAUserId);
        var reference = $"r2:v1/cdn/general/{tenant.ProductAId}/{Guid.NewGuid():N}.txt";
        await connection.ExecuteAsync("UPDATE dbo.CDN_Files SET File_Path=@reference WHERE ID=@fileId", new { reference, fileId });

        try
        {
            await repo.SoftDeleteFileAsync(fileId, tenant.ProductAId, tenant.ManagerAUserId);
            Assert.Equal(
                1,
                await connection.ExecuteScalarAsync<int>(
                    "SELECT CAST(Is_Deleted AS int) FROM dbo.CDN_Files WHERE ID=@fileId",
                    new { fileId }));
            var job = await connection.QuerySingleAsync<CdnObjectDeletionJob>("""
                SELECT TOP(1) JobId,FileId,ProductId,AccountId,Module,StorageProvider,BucketName,ObjectReference,AttemptCount
                FROM dbo.CdnObjectDeletionJobs
                WHERE FileId=@fileId
                """, new { fileId });
            Assert.Equal(tenant.ProductAId, job.ProductId);
            Assert.Equal("R2", job.StorageProvider);
            Assert.Equal(reference, job.ObjectReference);
            var duplicateFileId = await Insert(tenant.ProductAId, tenant.ManagerAUserId);
            await connection.ExecuteAsync(
                "UPDATE dbo.CDN_Files SET File_Path=@reference WHERE ID=@duplicateFileId",
                new { reference, duplicateFileId });
            Assert.Equal(CdnDeletionPreflight.ActiveReference, await new CdnObjectDeletionQueue(Config()).InspectAsync(job, default));
            await connection.ExecuteAsync(
                "UPDATE dbo.CdnObjectDeletionJobs SET Status='Blocked',TerminalAtUtc=SYSUTCDATETIME() WHERE JobId=@JobId",
                new { job.JobId });
            await repo.SoftDeleteFileAsync(duplicateFileId, tenant.ProductAId, tenant.ManagerAUserId);
            Assert.Equal(2, await connection.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.CdnObjectDeletionJobs
                WHERE BucketName=@BucketName AND ObjectReference=@reference
                """, new { BucketName = "fixture-private-bucket", reference }));
            var queue = new CdnObjectDeletionQueue(Config());
            var claimed = await queue.ClaimNextAsync(TimeSpan.FromMinutes(1), default);
            Assert.NotNull(claimed);
            Assert.Equal(1, claimed!.AttemptCount);
            await connection.ExecuteAsync("""
                UPDATE dbo.CdnObjectDeletionJobs
                SET LeaseUntilUtc=DATEADD(second,-1,SYSUTCDATETIME())
                WHERE JobId=@JobId
                """, new { claimed.JobId });
            var reclaimed = await queue.ClaimNextAsync(TimeSpan.FromMinutes(1), default);
            Assert.NotNull(reclaimed);
            Assert.Equal(claimed.JobId, reclaimed!.JobId);
            Assert.NotEqual(claimed.LeaseId, reclaimed.LeaseId);
            Assert.Equal(2, reclaimed.AttemptCount);
            Assert.Equal(
                2,
                await connection.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.CdnObjectDeletionAttempts WHERE JobId=@JobId",
                    new { claimed.JobId }));
            Assert.Equal(
                "LeaseExpired",
                await connection.ExecuteScalarAsync<string>(
                    "SELECT Outcome FROM dbo.CdnObjectDeletionAttempts WHERE JobId=@JobId AND AttemptNumber=1",
                    new { claimed.JobId }));
            job = reclaimed;
            Assert.Equal(CdnDeletionPreflight.Ready, await queue.InspectAsync(job, default));

            await connection.ExecuteAsync("""
                INSERT dbo.CdnObjectDeletionLegalHolds(HoldId,ProductId,AccountId,ObjectReference,ReasonReference,CreatedBy)
                VALUES(@HoldId,@ProductId,@AccountId,@reference,'synthetic-hold',@Actor)
                """, new
            {
                HoldId = Guid.NewGuid(),
                ProductId = tenant.ProductAId,
                AccountId = job.AccountId,
                reference,
                Actor = tenant.ManagerAUserId
            });
            Assert.Equal(CdnDeletionPreflight.LegalHold, await new CdnObjectDeletionQueue(Config()).InspectAsync(job, default));
            await connection.ExecuteAsync("""
                UPDATE dbo.CdnObjectDeletionJobs
                SET Status='Completed',TerminalAtUtc=SYSUTCDATETIME()
                WHERE JobId=@JobId
                """, new { job.JobId });
            var reusedFileId = await Insert(tenant.ProductAId, tenant.ManagerAUserId);
            await connection.ExecuteAsync(
                "UPDATE dbo.CDN_Files SET File_Path=@reference WHERE ID=@reusedFileId",
                new { reference, reusedFileId });
            await repo.SoftDeleteFileAsync(reusedFileId, tenant.ProductAId, tenant.ManagerAUserId);
            Assert.Equal(3, await connection.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.CdnObjectDeletionJobs
                WHERE BucketName=@BucketName AND ObjectReference=@reference
                """, new { BucketName = "fixture-private-bucket", reference }));

            var rollbackFileId = await Insert(tenant.ProductAId, tenant.ManagerAUserId);
            var rollbackReference = $"r2:v1/cdn/general/{tenant.ProductAId}/{Guid.NewGuid():N}.txt";
            await connection.ExecuteAsync(
                "UPDATE dbo.CDN_Files SET File_Path=@reference WHERE ID=@rollbackFileId",
                new { reference = rollbackReference, rollbackFileId });
            var trigger = "TR_CdnDeletionRollback_" + Guid.NewGuid().ToString("N");
            await connection.ExecuteAsync($"""
                CREATE TRIGGER dbo.[{trigger}] ON dbo.CdnObjectDeletionJobs AFTER INSERT AS BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted WHERE FileId={rollbackFileId}) THROW 51990,'synthetic enqueue failure',1;
                END
                """);
            try
            {
                await Assert.ThrowsAsync<SqlException>(() => repo.SoftDeleteFileAsync(
                    rollbackFileId,
                    tenant.ProductAId,
                    tenant.ManagerAUserId));
                Assert.Equal(
                    0,
                    await connection.ExecuteScalarAsync<int>(
                        "SELECT CAST(Is_Deleted AS int) FROM dbo.CDN_Files WHERE ID=@rollbackFileId",
                        new { rollbackFileId }));
                Assert.Equal(
                    0,
                    await connection.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM dbo.CdnObjectDeletionJobs WHERE FileId=@rollbackFileId",
                        new { rollbackFileId }));
            }
            finally
            {
                await connection.ExecuteAsync($"DROP TRIGGER IF EXISTS dbo.[{trigger}]");
            }
        }
        finally
        {
            // Fixture cleanup must not mask an assertion with a product FK error.
            // Every row is restricted to this newly generated tenant product.
            await connection.ExecuteAsync("""
                DELETE dbo.CdnObjectDeletionLegalHolds
                WHERE ProductId=@p;
                DELETE a
                FROM dbo.CdnObjectDeletionAttempts a
                JOIN dbo.CdnObjectDeletionJobs j ON j.JobId=a.JobId
                WHERE j.ProductId=@p;
                DELETE dbo.CdnObjectDeletionJobs
                WHERE ProductId=@p;
                DELETE dbo.CDN_Files
                WHERE Product_ID=@p
                """, new { p = tenant.ProductAId });
        }

        async Task<int> Insert(int productId, int userId) => await connection.ExecuteScalarAsync<int>("""
            INSERT dbo.CDN_Files(Product_ID,Uploaded_By,Module,Original_Name,Stored_Name,File_Path,Mime_Type,File_Size)
            VALUES(@productId,@userId,'general','synthetic.txt',@name,'pending.txt','text/plain',9);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { productId, userId, name = Guid.NewGuid().ToString("N") + ".txt" });
    }
}
