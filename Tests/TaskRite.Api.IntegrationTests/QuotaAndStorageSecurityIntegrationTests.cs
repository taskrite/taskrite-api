using System.Net;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.Audit;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Common;
using TaskRite.Api.Infrastructure.Common.Middleware;
using TaskRite.Api.Infrastructure.Departments;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "Security")]
public sealed class QuotaAndStorageSecurityIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _sql;
    public QuotaAndStorageSecurityIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    private IConfiguration Config(string mode = "SaaS") => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = _sql.ConnectionString,
        ["Deployment:Mode"] = mode,
        ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Repeat((byte)71, 32).ToArray())
    }).Build();

    [Theory]
    [InlineData("SaaS")]
    [InlineData("Enterprise")]
    public async Task GitLab_storage_lifecycle_preserves_blank_and_binds_product_origin(string mode)
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var config = Config(mode);
        var protector = new GitLabTokenProtector(config);
        var service = new GitLabConnectionStore(config, protector, new GitLabEgressPolicy(config, new PublicDns()));
        const string origin = "https://gitlab.fixture.test";
        try
        {
            await service.SaveProductConfigsAsync(
                data.ProductAId,
                new() { new() { BaseUrl = origin, ProjectId = "1", PersonalAccessToken = "synthetic-first" } });
            var dto = (await service.GetProductConfigsAsync(data.ProductAId)).Single();
            var stored = await c.ExecuteScalarAsync<string>(
                "SELECT PersonalAccessToken FROM dbo.Product_Git_Integrations WHERE Id=@Id",
                new { dto.Id });
            Assert.StartsWith("enc:v3:", stored);
            Assert.DoesNotContain("synthetic-first", stored);
            Assert.DoesNotContain("synthetic-first", JsonSerializer.Serialize(dto));
            var internalRecord = await service.GetProductConfigWithTokenAsync(data.ProductAId, dto.Id);
            Assert.Equal("synthetic-first", internalRecord!.PersonalAccessToken);
            Assert.DoesNotContain("synthetic-first", JsonSerializer.Serialize(internalRecord));
            Assert.Null(await service.GetProductConfigWithTokenAsync(data.ProductBId, dto.Id));
            await service.SaveProductConfigsAsync(
                data.ProductAId,
                new() { new() { Id = dto.Id, BaseUrl = origin, ProjectId = "1", PersonalAccessToken = " " } });
            Assert.Equal(
                stored,
                await c.ExecuteScalarAsync<string>(
                    "SELECT PersonalAccessToken FROM dbo.Product_Git_Integrations WHERE Id=@Id",
                    new { dto.Id }));
            // An API caller cannot inject an envelope copied from another tenant as stored ciphertext.
            await service.SaveProductConfigsAsync(
                data.ProductAId,
                new() { new() { Id = dto.Id, BaseUrl = origin, ProjectId = "1", PersonalAccessToken = stored } });
            Assert.Equal(stored, (await service.GetProductConfigWithTokenAsync(data.ProductAId, dto.Id))!.PersonalAccessToken);
            await service.SaveProductConfigsAsync(
                data.ProductAId,
                new() { new() { Id = dto.Id, BaseUrl = origin, ProjectId = "1", PersonalAccessToken = "synthetic-replaced" } });
            Assert.Equal(
                "synthetic-replaced",
                (await service.GetProductConfigWithTokenAsync(data.ProductAId, dto.Id))!.PersonalAccessToken);
            await c.ExecuteAsync(
                "UPDATE dbo.Product_Git_Integrations SET BaseUrl='https://other.fixture.test' WHERE Id=@Id",
                new { dto.Id });
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.GetProductConfigWithTokenAsync(data.ProductAId, dto.Id));
            Assert.Null(error.InnerException);
            Assert.DoesNotContain("synthetic-replaced", error.ToString());
            await service.DeleteProductConfigAsync(data.ProductBId, dto.Id);
            Assert.Single(await service.GetProductConfigsAsync(data.ProductAId));
            await service.DeleteProductConfigAsync(data.ProductAId, dto.Id);
            Assert.Empty(await service.GetProductConfigsAsync(data.ProductAId));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Product_Git_Integrations WHERE ProductId=@p", new { p = data.ProductAId });
        }
    }

    [Fact]
    public async Task Error_capture_excludes_query_path_values_exception_and_headers_from_all_owned_surfaces()
    {
        const string secret = "synthetic-verification-and-access-secret";
        var logger = new CaptureLogger<AdminErrorEventCaptureMiddleware>();
        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/api/verify/" + secret;
        ctx.Request.QueryString = new QueryString("?access_token=" + secret + "&token=" + secret);
        ctx.Request.Headers.Authorization = "Bearer " + secret;
        ctx.TraceIdentifier = Guid.NewGuid().ToString("N");
        ctx.SetEndpoint(new RouteEndpoint(
            _ => Task.CompletedTask,
            RoutePatternFactory.Parse("/api/verify/{token}"),
            0,
            EndpointMetadataCollection.Empty,
            "fixture"));
        ctx.Response.Body = new MemoryStream();
        var middleware = new AdminErrorEventCaptureMiddleware(
            _ => throw new InvalidOperationException(secret, new Exception(secret)),
            Config(),
            logger);
        try
        {
            await middleware.InvokeAsync(ctx);
            Assert.Equal(500, ctx.Response.StatusCode);
            ctx.Response.Body.Position = 0;
            var body = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
            Assert.DoesNotContain(secret, body);
            Assert.Contains(ctx.TraceIdentifier, body);
            Assert.DoesNotContain(secret, string.Join("\n", logger.Messages));
            await using var c = await _sql.OpenConnectionAsync();
            var row = await c.QuerySingleAsync(
                "SELECT Endpoint,Message FROM dbo.System_Admin_ErrorEvents WHERE TraceId=@trace",
                new { trace = ctx.TraceIdentifier });
            Assert.Equal("/api/verify/{token}", (string)row.Endpoint);
            Assert.Equal("capture:v1|InvalidOperationException", (string)row.Message);
            Assert.DoesNotContain(secret, JsonSerializer.Serialize((object)row));
        }
        finally
        {
            await using var c = await _sql.OpenConnectionAsync();
            await c.ExecuteAsync("DELETE dbo.System_Admin_ErrorEvents WHERE TraceId=@trace", new { trace = ctx.TraceIdentifier });
        }
    }

    [Fact]
    public async Task Last_department_slot_is_shared_between_products_but_independent_between_accounts()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var product2 = await f.NewProductAsync();
        var config = Config();
        var repository = new DepartmentRepository(config);
        await c.ExecuteAsync(
            "INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue) VALUES(@plan,'MaxDepartments',1,1)",
            new { plan = f.Plan });
        await c.ExecuteAsync("""
            DELETE dbo.Department_Users
            WHERE Department_ID IN(SELECT ID FROM dbo.Departments WHERE Product_ID IN @p);
            DELETE dbo.Departments
            WHERE Product_ID IN @p
            """, new { p = new[] { f.Data.ProductAId, f.Data.ProductBId } });
        async Task<bool> Create(int p)
        {
            try
            {
                await repository.CreateAsync(p, f.Data.ManagerAUserId, new() { Name = "Quota department" });
                return true;
            }
            catch (AccountQuotaExceededException)
            {
                return false;
            }
        }
        try
        {
            var results = await Task.WhenAll(Create(f.Data.ProductAId), Create(product2));
            Assert.Single(results.Where(x => x));
            Assert.True(await Create(f.Data.ProductBId));
            var department = await c.ExecuteScalarAsync<int>(
                "SELECT TOP 1 ID FROM dbo.Departments WHERE Product_ID IN @p",
                new { p = new[] { f.Data.ProductAId, product2 } });
            await c.ExecuteAsync("UPDATE dbo.Departments SET Is_Deleted=1 WHERE ID=@department", new { department });
            Assert.True(await Create(product2));
        }
        finally
        {
            await c.ExecuteAsync(
                "DELETE dbo.Departments WHERE Product_ID IN @p",
                new { p = new[] { f.Data.ProductAId, f.Data.ProductBId, product2 } });
        }
    }

    [Fact]
    public async Task Concurrent_uploads_share_last_bytes_and_failed_copy_releases_admission()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var product2 = await f.NewProductAsync();
        var repo = new CdnRepository(Config());
        await c.ExecuteAsync(
            "INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue) VALUES(@plan,'StorageMb',1,1)",
            new { plan = f.Plan });
        var copied = 0;
        CdnStoredFile File(int p)
            => new()
            {
                ProductId = p,
                UploadedBy = f.Data.ManagerAUserId,
                Module = "general",
                OriginalName = "synthetic.txt",
                StoredName = Guid.NewGuid() + ".txt",
                FilePath = "",
                MimeType = "text/plain",
                FileSize = 700000
            };
        async Task<bool> Upload(int p)
        {
            try
            {
                await repo.InsertFileAtomicallyAsync(File(p), async ct =>
                {
                    Interlocked.Increment(ref copied);
                    await Task.Delay(25, ct);
                    return "general/fixture.txt";
                });
                return true;
            }
            catch (AccountQuotaExceededException)
            {
                return false;
            }
        }
        try
        {
            await Assert.ThrowsAsync<IOException>(() => repo.InsertFileAtomicallyAsync(
                File(f.Data.ProductAId),
                _ => throw new IOException("Synthetic copy failure")));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CDN_Files WHERE Product_ID=@p", new { p = f.Data.ProductAId }));
            var results = await Task.WhenAll(Upload(f.Data.ProductAId), Upload(product2));
            Assert.Single(results.Where(x => x));
            Assert.Equal(1, copied);
            Assert.True(await Upload(f.Data.ProductBId));
            // Preserve the existing 30-day trash policy; recent trash continues consuming bytes.
            await c.ExecuteAsync(
                "UPDATE dbo.CDN_Files SET Is_Deleted=1,Deleted_At=SYSUTCDATETIME() WHERE Product_ID IN @p",
                new { p = new[] { f.Data.ProductAId, product2 } });
            Assert.False(await Upload(product2));
            await c.ExecuteAsync("""
                UPDATE dbo.CDN_Files
                SET Deleted_At=DATEADD(DAY,-31,SYSUTCDATETIME())
                WHERE Product_ID IN @p
                """, new { p = new[] { f.Data.ProductAId, product2 } });
            Assert.True(await Upload(product2));
        }
        finally
        {
            await c.ExecuteAsync(
                "DELETE dbo.CDN_Files WHERE Product_ID IN @p",
                new { p = new[] { f.Data.ProductAId, f.Data.ProductBId, product2 } });
        }
    }

    [Fact]
    public async Task Enterprise_accountless_upload_and_department_creation_keep_existing_behavior()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var repo = new CdnRepository(Config("Enterprise"));
        var departments = new DepartmentRepository(Config("Enterprise"));
        try
        {
            await c.ExecuteAsync("UPDATE dbo.Products SET AccountId=NULL WHERE ID=@p", new { p = d.ProductAId });
            await departments.CreateAsync(d.ProductAId, d.ManagerAUserId, new() { Name = "Enterprise fixture" });
            await repo.InsertFileAtomicallyAsync(
                new()
                {
                    ProductId = d.ProductAId,
                    UploadedBy = d.ManagerAUserId,
                    Module = "general",
                    OriginalName = "e.txt",
                    StoredName = "e.txt",
                    FilePath = "",
                    MimeType = "text/plain",
                    FileSize = 2000000
                },
                _ => Task.FromResult("general/fixture.txt"));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.CDN_Files WHERE Product_ID=@p", new { p = d.ProductAId });
        }
    }

    [Fact]
    public async Task Metadata_failure_cleans_physical_file_and_retry_does_not_leak_quota()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var config = Config();
        var repo = new CdnRepository(config);
        await c.ExecuteAsync(
            "INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue) VALUES(@plan,'StorageMb',1,1)",
            new { plan = f.Plan });
        var root = Path.Combine(Path.GetTempPath(), "taskrite-storage-" + Guid.NewGuid().ToString("N"));
        var storageConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:RootPath"] = root })
            .Build();
        var environment = new FixtureEnvironment(root);
        var storage = new CdnStorage(new PrivateStorageRouter(storageConfig, environment, new DeferredR2Storage(storageConfig)));
        var billing = new BillingService(
            new FixtureUser(f.Data.ManagerAUserId),
            new MailFixture.SaasFixtureEntitlement(),
            new BillingRepository(config),
            config);
        var service = new CdnService(billing, repo, storage, new QuietNotifier(), new CdnEntityAuthorizer(null!));
        var trigger = "FileFailure_" + Guid.NewGuid().ToString("N");
        await c.ExecuteAsync($"""
            CREATE TRIGGER dbo.[{trigger}] ON dbo.CDN_Files AFTER INSERT AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE Product_ID={f.Data.ProductAId}) THROW 51000,
                'Synthetic file metadata failure',1;
            END
            """);
        var request = new CdnUploadRequest
        {
            ProductId = f.Data.ProductAId,
            Module = "general",
            OriginalName = "fixture.txt",
            MimeType = "text/plain",
            FileSize = 5,
            WriteToStreamAsync = (stream, ct) => stream.WriteAsync("hello"u8.ToArray(), ct).AsTask()
        };
        try
        {
            await Assert.ThrowsAsync<SqlException>(() => service.UploadAsync(f.Data.ManagerAUserId, request));
            Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CDN_Files WHERE Product_ID=@p", new { p = f.Data.ProductAId }));
            await c.ExecuteAsync($"DROP TRIGGER dbo.[{trigger}]");
            request.FileSize = 6;
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.UploadAsync(f.Data.ManagerAUserId, request));
            Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            request.FileSize = 5;
            var retry = await service.UploadAsync(f.Data.ManagerAUserId, request);
            Assert.True(retry.Succeeded);
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            Assert.Single(files);
            Assert.Equal("hello", await File.ReadAllTextAsync(files[0]));
        }
        finally
        {
            await c.ExecuteAsync($"IF OBJECT_ID('dbo.{trigger}','TR') IS NOT NULL DROP TRIGGER dbo.[{trigger}]");
            await c.ExecuteAsync("DELETE dbo.CDN_Files WHERE Product_ID=@p", new { p = f.Data.ProductAId });
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(root));
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task GitLab_management_rejects_anonymous_and_other_tenant_before_read_or_mutation()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        var config = Config();
        var permission = new GitLabPermissionService(new FixtureUser(data.ManagerAUserId), new GitLabPermissionRepository(config), null!);
        Assert.False((await permission.AuthorizeAsync(data.ProductBId, null, GitLabPermissionKeys.IntegrationManage)).Succeeded);
        var access = new GitLabIntegrationAccessRepository(config);
        foreach (var user in new ICurrentUserService[] { new FixtureUser(data.ManagerAUserId), new AnonymousUser() })
        {
            var management = new GitLabIntegrationManagementService(
                user,
                access,
                null!,
                permission,
                null!,
                new MemoryCache(new MemoryCacheOptions()),
                new GitLabEgressPolicy(config, new PublicDns()));
            Assert.False((await management.GetConfigAsync(data.ProductBId)).Succeeded);
            Assert.False(
                (await management.SaveConfigAsync(
                    data.ProductBId,
                    new() { BaseUrl = "https://gitlab.fixture.test", PersonalAccessToken = "synthetic-unauthorized" })).Succeeded);
            Assert.False((await management.DeleteConfigAsync(data.ProductBId, 123)).Succeeded);
        }
    }

    private sealed class AnonymousUser : ICurrentUserService
    {
        public int UserId => 0;
        public bool IsAuthenticated => false;
    }

    [Fact]
    public async Task Retried_upload_has_one_row_and_copy_even_at_full_quota_and_is_resource_bound()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var repo = new CdnRepository(Config());
        await c.ExecuteAsync(
            "INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue) VALUES(@plan,'StorageMb',1,1)",
            new { plan = f.Plan });
        var key = Guid.NewGuid();
        var copied = 0;
        CdnStoredFile File(int product)
            => new()
            {
                UploadRequestId = key,
                ProductId = product,
                UploadedBy = f.Data.ManagerAUserId,
                Module = "general",
                OriginalName = "fixture.txt",
                StoredName = Guid.NewGuid().ToString("N") + ".txt",
                MimeType = "text/plain",
                FileSize = 700000
            };
        Task<int> Upload(int product) => repo.InsertFileAtomicallyAsync(File(product), _ =>
        {
            Interlocked.Increment(ref copied);
            return Task.FromResult("general/fixture.txt");
        });
        try
        {
            var results = await Task.WhenAll(Upload(f.Data.ProductAId), Upload(f.Data.ProductAId));
            Assert.Equal(results[0], results[1]);
            Assert.Equal(1, copied);
            Assert.Equal(results[0], await Upload(f.Data.ProductAId));
            Assert.Equal(1, copied);
            var mismatched = File(f.Data.ProductAId);
            mismatched.FileSize = 1;
            await Assert.ThrowsAsync<AccountQuotaExceededException>(() => repo.InsertFileAtomicallyAsync(
                mismatched,
                _ => throw new InvalidOperationException("Replay must not copy")));
            Assert.NotEqual(results[0], await Upload(f.Data.ProductBId));
            Assert.Equal(2, copied);
            await repo.SoftDeleteFileAsync(results[0], f.Data.ProductAId, f.Data.ManagerAUserId);
            await Assert.ThrowsAsync<AccountQuotaExceededException>(() => Upload(f.Data.ProductAId));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.CDN_Files WHERE Product_ID IN @p", new { p = new[] { f.Data.ProductAId, f.Data.ProductBId } });
        }
    }

    [Fact]
    public async Task Single_file_limit_is_checked_inside_admission_before_copy()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var repo = new CdnRepository(Config());
        await c.ExecuteAsync("""
            INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue)
            VALUES(@plan,'StorageMb',1,10),(@plan,'MaxUploadFileMb',1,1)
            """, new { plan = f.Plan });
        var copied = false;
        await Assert.ThrowsAsync<AccountQuotaExceededException>(() => repo.InsertFileAtomicallyAsync(
            new()
            {
                UploadRequestId = Guid.NewGuid(),
                ProductId = f.Data.ProductAId,
                UploadedBy = f.Data.ManagerAUserId,
                Module = "general",
                OriginalName = "fixture.txt",
                StoredName = "fixture.txt",
                MimeType = "text/plain",
                FileSize = 1048577
            },
            _ =>
            {
                copied = true;
                return Task.FromResult("general/fixture.txt");
            }));
        Assert.False(copied);
    }

    [Fact]
    public async Task Department_write_failure_rolls_back_admission_and_retry_uses_the_slot()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var repo = new DepartmentRepository(Config());
        await c.ExecuteAsync(
            "INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue) VALUES(@plan,'MaxDepartments',1,10)",
            new { plan = f.Plan });
        var before = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.Departments WHERE Product_ID=@p",
            new { p = f.Data.ProductAId });
        var trigger = "DepartmentFailure_" + Guid.NewGuid().ToString("N");
        await c.ExecuteAsync($"""
            CREATE TRIGGER dbo.[{trigger}] ON dbo.Departments AFTER INSERT AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE Product_ID={f.Data.ProductAId}) THROW 51000,
                'Synthetic department failure',1;
            END
            """);
        try
        {
            await Assert.ThrowsAsync<SqlException>(() => repo.CreateAsync(
                f.Data.ProductAId,
                f.Data.ManagerAUserId,
                new() { Name = "Rollback fixture" }));
            Assert.Equal(
                before,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Departments WHERE Product_ID=@p", new { p = f.Data.ProductAId }));
            await c.ExecuteAsync($"DROP TRIGGER dbo.[{trigger}]");
            Assert.True(await repo.CreateAsync(f.Data.ProductAId, f.Data.ManagerAUserId, new() { Name = "Retry fixture" }) > 0);
        }
        finally
        {
            await c.ExecuteAsync($"IF OBJECT_ID('dbo.{trigger}','TR') IS NOT NULL DROP TRIGGER dbo.[{trigger}]");
        }
    }

    [Fact]
    public async Task Recovery_removes_only_aged_generated_orphans_and_expired_trash()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var root = Path.Combine(Path.GetTempPath(), "taskrite-storage-recovery-" + Guid.NewGuid().ToString("N"));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _sql.ConnectionString,
                ["Deployment:Mode"] = "SaaS",
                ["FileStorage:RootPath"] = root
            })
            .Build();
        var paths = new FileStoragePaths(config, new FixtureEnvironment(root));
        var dir = Path.Combine(paths.CdnRoot, "general", f.Data.ProductAId.ToString());
        Directory.CreateDirectory(dir);
        var preserved = new List<string>();
        async Task<string> NewFile(bool old = true, string? name = null)
        {
            var path = Path.Combine(dir, name ?? Guid.NewGuid().ToString("N") + ".txt");
            await File.WriteAllTextAsync(path, "synthetic");
            if (old)
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
            return path;
        }
        async Task<int> Metadata(string path, bool deleted, bool expired)
        {
            var relative = $"general/{f.Data.ProductAId}/{Path.GetFileName(path)}";
            return await c.ExecuteScalarAsync<int>("""
                INSERT dbo.CDN_Files(Product_ID,Uploaded_By,Module,Original_Name,Stored_Name,File_Path,Mime_Type,File_Size,
                    Is_Deleted,Deleted_At)
                VALUES(@p,@u,'general','fixture.txt',@name,@relative,'text/plain',9,@deleted,@date);
                SELECT CAST(SCOPE_IDENTITY() AS int)
                """,
                    new
                    {
                        p = f.Data.ProductAId,
                        u = f.Data.ManagerAUserId,
                        name = Path.GetFileName(path),
                        relative,
                        deleted,
                        date = deleted ? (DateTime?)DateTime.UtcNow.AddDays(expired ? -31 : -2) : null
                    });
        }
        try
        {
            var active = await NewFile();
            var activeId = await Metadata(active, false, false);
            preserved.Add(active);
            await c.ExecuteAsync("UPDATE dbo.CDN_Files SET File_Path='uploads/'+File_Path WHERE ID=@activeId", new { activeId });
            var noncanonical = Path.Combine(paths.CdnRoot, "general", "0" + f.Data.ProductAId);
            Directory.CreateDirectory(noncanonical);
            var noncanonicalFile = Path.Combine(noncanonical, Guid.NewGuid().ToString("N") + ".txt");
            await File.WriteAllTextAsync(noncanonicalFile, "synthetic");
            File.SetLastWriteTimeUtc(noncanonicalFile, DateTime.UtcNow.AddDays(-2));
            preserved.Add(noncanonicalFile);
            var trash = await NewFile();
            await Metadata(trash, true, false);
            preserved.Add(trash);
            var expired = await NewFile();
            await Metadata(expired, true, true);
            await NewFile();
            await NewFile(name: Guid.NewGuid().ToString("N") + ".txt." + Guid.NewGuid().ToString("N") + ".upload");
            preserved.Add(await NewFile(false));
            preserved.Add(await NewFile(name: "legacy-unrecognized.txt"));
            var worker = new CdnUploadRecovery(config, new FixtureEnvironment(root), NullLogger<CdnUploadRecovery>.Instance);
            Assert.Equal(3, await worker.ReconcileAsync());
            Assert.All(preserved, path => Assert.True(File.Exists(path)));
            Assert.False(File.Exists(expired));
            Assert.Equal(0, await worker.ReconcileAsync());
            var retainedOrphan = await NewFile();
            var missing = new SqlConnectionStringBuilder(_sql.ConnectionString)
            {
                InitialCatalog = "TaskRite_Missing_Test_" + Guid.NewGuid().ToString("N"),
                ConnectTimeout = 1
            };
            var failedConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = missing.ConnectionString,
                    ["FileStorage:RootPath"] = root
                })
                .Build();
            var failedWorker = new CdnUploadRecovery(failedConfig, new FixtureEnvironment(root), NullLogger<CdnUploadRecovery>.Instance);
            await Assert.ThrowsAsync<SqlException>(() => failedWorker.ReconcileAsync());
            Assert.True(File.Exists(retainedOrphan));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.CDN_Files WHERE Product_ID=@p", new { p = f.Data.ProductAId });
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(root));
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(root));
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Authorized_token_replace_and_remove_audit_actor_without_secret_values()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var config = Config();
        var user = new FixtureUser(data.ManagerAUserId);
        var audit = new AuditLogService(new AuditLogRepository(config), user, new FixtureAuditContext());
        var permission = new GitLabPermissionService(user, new GitLabPermissionRepository(config), audit);
        var policy = new GitLabEgressPolicy(config, new PublicDns());
        var gitlab = new GitLabConnectionStore(config, new GitLabTokenProtector(config), policy);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var management = new GitLabIntegrationManagementService(
            user,
            new GitLabIntegrationAccessRepository(config),
            gitlab,
            permission,
            audit,
            cache,
            policy);
        var item = new ProductGitIntegrationItemRequest
        {
            BaseUrl = "https://gitlab.fixture.test",
            ProjectId = "1",
            ProjectName = "Synthetic fixture",
            PersonalAccessToken = "synthetic-audit-first"
        };
        try
        {
            Assert.True((await management.SaveConfigAsync(data.ProductAId, new() { Configs = new() { item } })).Succeeded);
            item.Id = (await gitlab.GetProductConfigsAsync(data.ProductAId)).Single().Id;
            item.PersonalAccessToken = "synthetic-audit-replaced";
            Assert.True((await management.SaveConfigAsync(data.ProductAId, new() { Configs = new() { item } })).Succeeded);
            Assert.True((await management.DeleteConfigAsync(data.ProductAId, item.Id.Value)).Succeeded);
            var rows = (await c.QueryAsync("""
                SELECT ActorUserId,Action,OldValuesJson,NewValuesJson,MetadataJson
                FROM dbo.Audit_Logs
                WHERE ProductId=@p
                """, new { p = data.ProductAId })).ToList();
            Assert.All(rows, row => Assert.Equal(data.ManagerAUserId, (int)row.ActorUserId));
            Assert.Contains(rows, row => (string)row.Action == AuditActions.GitLabTokenReplaced);
            Assert.Contains(rows, row => (string)row.Action == AuditActions.GitLabConnectionRemoved);
            var json = JsonSerializer.Serialize(rows);
            Assert.DoesNotContain("synthetic-audit-first", json);
            Assert.DoesNotContain("synthetic-audit-replaced", json);
            Assert.Contains("REDACTED", json);
        }
        finally
        {
            await c.ExecuteAsync("""
                DELETE dbo.Audit_Logs
                WHERE ProductId=@p;
                DELETE dbo.Product_Git_Integrations
                WHERE ProductId=@p
                """, new { p = data.ProductAId });
        }
    }

    [Fact]
    public async Task Strict_schema_refuses_plaintext_credential_storage()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync(
            """
            INSERT dbo.Product_Git_Integrations(ProductId,Provider,BaseUrl,ProjectId,PersonalAccessToken)
            VALUES(@p,'gitlab','https://gitlab.fixture.test','1','synthetic-plaintext')
            """,
            new { p = data.ProductAId }));
    }

    private sealed class FixtureAuditContext : IAuditRequestContext
    {
        public AuditRequestContextSnapshot GetCurrent()
            => new("127.0.0.1", "Synthetic fixture", "storage-fixture", Guid.NewGuid().ToString("N"));
    }

    [Theory]
    [InlineData("departments")]
    [InlineData("storage")]
    [InlineData("products")]
    [InlineData("users")]
    public async Task Current_Free_plan_all_quota_boundaries_are_enforced(string metric)
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var second = await f.NewProductAsync();
        // Clone existing Free limits into a private fixture plan; never mutate the global Free plan.
        await c.ExecuteAsync("""
            DELETE dbo.PlanFeatures
            WHERE PlanId=@plan;
            INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue)
            SELECT @plan,pf.FeatureKey,pf.IsEnabled,pf.LimitValue
            FROM dbo.PlanFeatures pf
            JOIN dbo.Plans p ON p.Id=pf.PlanId
            WHERE p.Code='free'
            """, new { plan = f.Plan });
        var limits = (await c.QueryAsync<(string FeatureKey, int LimitValue)>("""
            SELECT FeatureKey,LimitValue
            FROM dbo.PlanFeatures
            WHERE PlanId=@plan AND FeatureKey IN ('MaxUsers','MaxProducts','MaxDepartments','StorageMb','MaxUploadFileMb')
            """, new { plan = f.Plan })).ToDictionary(x => x.FeatureKey, x => x.LimitValue);
        Assert.Equal(5, limits["MaxUsers"]);
        Assert.Equal(3, limits["MaxProducts"]);
        Assert.Equal(10, limits["MaxDepartments"]);
        Assert.Equal(512, limits["StorageMb"]);
        Assert.Equal(10, limits["MaxUploadFileMb"]);
        try
        {
            if (metric == "departments")
            {
                await c.ExecuteAsync("""
                    DELETE dbo.Department_Users
                    WHERE Department_ID IN(SELECT ID FROM dbo.Departments WHERE Product_ID=@p);
                    DELETE dbo.Departments
                    WHERE Product_ID=@p
                    """, new { p = f.Data.ProductAId });
                for (var i = 0; i < limits["MaxDepartments"] - 1; i++)
                    await c.ExecuteAsync(
                        "INSERT dbo.Departments(Product_ID,Name,Is_Deleted) VALUES(@p,'Synthetic prior usage',0)",
                        new { p = f.Data.ProductAId });
                var repo = new DepartmentRepository(Config());
                async Task<bool> Add(int product)
                {
                    try
                    {
                        await repo.CreateAsync(product, f.Data.ManagerAUserId, new() { Name = "Free last slot" });
                        return true;
                    }
                    catch (AccountQuotaExceededException)
                    {
                        return false;
                    }
                }
                Assert.Single((await Task.WhenAll(Add(f.Data.ProductAId), Add(second))).Where(x => x));
                Assert.Equal(
                    limits["MaxDepartments"],
                    await c.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM dbo.Departments WHERE Product_ID IN @p AND Is_Deleted=0",
                        new { p = new[] { f.Data.ProductAId, second } }));
            }
            else if (metric == "products")
            {
                async Task<bool> Add()
                {
                    try
                    {
                        await f.NewProductAsync();
                        return true;
                    }
                    catch (AccountQuotaExceededException)
                    {
                        return false;
                    }
                }
                Assert.Single((await Task.WhenAll(Add(), Add())).Where(x => x));
                Assert.Equal(
                    limits["MaxProducts"],
                    await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Products WHERE AccountId=@id", new { id = f.AccountA }));
            }
            else if (metric == "users")
            {
                var extra = new List<int> { f.Data.OutsiderBUserId };
                for (var i = 0; i < 2; i++)
                {
                    var name = "free_quota_" + Guid.NewGuid().ToString("N");
                    var user = await c.ExecuteScalarAsync<int>("""
                        INSERT dbo.Users(Username,Password,Mail,Role_ID,Is_Active,Is_Delete,Insert_Datetime,IsEmailVerified)
                        VALUES(@name,'synthetic-hash',@mail,1,1,0,GETDATE(),1);
                        SELECT CAST(SCOPE_IDENTITY() AS int)
                        """, new { name, mail = "q_" + Guid.NewGuid().ToString("N")[..20] + "@fixture.invalid" });
                    f.ExtraUsers.Add(user);
                    extra.Add(user);
                }
                foreach (var user in extra)
                    await c.ExecuteAsync(
                        "INSERT dbo.AccountUsers(AccountId,UserId,Role) VALUES(@account,@user,'member')",
                        new { account = f.AccountA, user });
                Assert.Equal(limits["MaxUsers"] - 1, await f.SeatsAsync(f.AccountA));
                var a = await f.InviteAsync(f.Data.ProductAId, f.Data.MemberAUserId);
                var v = await f.InviteAsync(second, f.Data.ViewerAUserId);
                Assert.Single((await Task.WhenAll(
                    f.AcceptAsync(a, f.Data.ProductAId, f.Data.MemberAUserId),
                    f.AcceptAsync(v, second, f.Data.ViewerAUserId))).Where(x => x));
                Assert.Equal(limits["MaxUsers"], await f.SeatsAsync(f.AccountA));
            }
            else
            {
                var copied = false;
                var size = (long)limits["MaxUploadFileMb"] * 1048576 + 1;
                var fileRepo = new CdnRepository(Config());
                await Assert.ThrowsAsync<AccountQuotaExceededException>(() => fileRepo.InsertFileAtomicallyAsync(
                    new()
                    {
                        ProductId = f.Data.ProductAId,
                        UploadedBy = f.Data.ManagerAUserId,
                        Module = "general",
                        OriginalName = "oversize.txt",
                        StoredName = "oversize.txt",
                        MimeType = "text/plain",
                        FileSize = size
                    },
                    _ =>
                    {
                        copied = true;
                        return Task.FromResult("general/oversize.txt");
                    }));
                Assert.False(copied);
                var priorBytes = (long)limits["StorageMb"] * 1048576 - 700000;
                await c.ExecuteAsync("""
                    INSERT dbo.CDN_Files(Product_ID,Uploaded_By,Module,Original_Name,Stored_Name,File_Path,Mime_Type,File_Size)
                    VALUES(@p,@u,'general','synthetic-prior-usage.txt','fixture.txt','general/prior-fixture.txt','text/plain',
                        @priorBytes)
                    """, new { p = f.Data.ProductAId, u = f.Data.ManagerAUserId, priorBytes });
                var repo = new CdnRepository(Config());
                async Task<bool> Add(int product)
                {
                    try
                    {
                        await repo.InsertFileAtomicallyAsync(
                            new()
                            {
                                ProductId = product,
                                UploadedBy = f.Data.ManagerAUserId,
                                Module = "general",
                                OriginalName = "fixture.txt",
                                StoredName = Guid.NewGuid().ToString("N") + ".txt",
                                MimeType = "text/plain",
                                FileSize = 700000
                            },
                            _ => Task.FromResult("general/fixture.txt"));
                        return true;
                    }
                    catch (AccountQuotaExceededException)
                    {
                        return false;
                    }
                }
                Assert.Single((await Task.WhenAll(Add(f.Data.ProductAId), Add(second))).Where(x => x));
                Assert.Equal(
                    (long)limits["StorageMb"] * 1048576,
                    await c.ExecuteScalarAsync<long>(
                        "SELECT SUM(CAST(File_Size AS bigint)) FROM dbo.CDN_Files WHERE Product_ID IN @p",
                        new { p = new[] { f.Data.ProductAId, second } }));
            }
        }
        finally
        {
            await c.ExecuteAsync("""
                DELETE dbo.CDN_Files
                WHERE Product_ID IN @p;
                DELETE dbo.Departments
                WHERE Product_ID IN @p
                """, new { p = new[] { f.Data.ProductAId, second } });
        }
    }

    private sealed class FixtureUser(int id) : ICurrentUserService
    {
        public int UserId => id;
        public bool IsAuthenticated => true;
    }

    private sealed class QuietNotifier : ICdnRealtimeNotifier
    {
        public Task FileUploadedAsync(int p, CdnFileUploadedNotification n, CancellationToken ct = default) => Task.CompletedTask;
        public Task FileDeletedAsync(CdnFileDeletedNotification n, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixtureEnvironment(string root) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "TaskRite.Tests";
        public string ContentRootPath { get; set; } = root;
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class PublicDns : IOutboundDnsResolver
    {
        public Task<IPAddress[]> GetHostAddressesAsync(string h, CancellationToken ct = default)
            => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });
    }

    private sealed class NeverHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No HTTP in storage tests");
    }

    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();
        public bool IsEnabled(LogLevel l) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel l, EventId e, TState state, Exception? ex, Func<TState, Exception?, string> format)
            => Messages.Add(format(state, ex) + (ex?.ToString() ?? ""));
    }
}
