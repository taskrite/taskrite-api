using System.Reflection;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Application.TimeEntries;
using TaskRite.Api.Application.TimeEntries.Models;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Controllers;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Audit;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Tests.TenantRemediation;

public sealed class CriticalTenantIsolationRemediationTests
{
    [Xunit.Fact]
    public async Task Confirmed_tenant_findings_and_authorized_paths_remain_closed()
    {
        var results = new List<object>();
        int failed = 0;
        async Task Check(string name, Func<Task> test)
        {
            try
            {
                await test();
                results.Add(new { name, status = "PASS" });
                Console.WriteLine("PASS " + name);
            }
            catch (Exception e)
            {
                failed++;
                results.Add(new { name, status = "FAIL", error = e.GetType().Name, message = e.Message });
                Console.WriteLine("FAIL " + name + ": " + e.Message);
            }
        }
        void Assert(bool value, string message)
        {
            if (!value)
                throw new InvalidOperationException(message);
        }
        var feature = new ControllerFeature();
        var parts = new ApplicationPartManager();
        parts.ApplicationParts.Add(new AssemblyPart(typeof(TasksController).Assembly));
        parts.FeatureProviders.Add(new ControllerFeatureProvider());
        parts.PopulateFeature(feature);
        Console.WriteLine("MVC controller types " + feature.Controllers.Count);
        var config = new ConfigurationBuilder().Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var receive = new RealtimeGroupAuthorization(config, services.GetRequiredService<IServiceScopeFactory>());
        // These are the production non-Task branches: neither method opens SQL.
        foreach (var module in new[] { "chat", "tickets", "tasks" })
            await Check("REGRESSION_private_" + module + "_attachment_metadata_must_be_denied_to_product_only_member", async () =>
            {
                var hub = new CapturingHub();
                var notifier = new CdnRealtimeNotifier(hub, NullLogger<CdnRealtimeNotifier>.Instance);
                await notifier.FileUploadedAsync(
                    20,
                    new()
                    {
                        File = new()
                        {
                            Id = 7,
                            Module = module,
                            EntityId = 300,
                            OriginalName = "synthetic-private-payroll.pdf",
                            MimeType = "application/pdf",
                            FileSize = 64,
                            Url = "/api/cdn/file/7"
                        }
                    });
                Assert(hub.GroupName == "product_20" && hub.Method == "CdnFileUploaded", "Producer contract changed; reassess path");
                Assert(JsonSerializer.Serialize(hub.Payload).Contains("synthetic-private-payroll.pdf"), "Producer no longer exposes the private name; reassess");
                var allowed = await receive.CanReceiveAsync(hub.Method, new RealtimeGroupScope(20), 30, default);
                Assert(
                    !allowed,
                    "Actual CanReceiveAsync returned true; product-only recipient receives file name, entity ID and URL without entity ACL. This is metadata, not a successful R2 download.");
            });
        foreach (var companyCase in new[] { "other-company", "same-company-other-product" })
            await Check("CDN_" + companyCase + "_no_bytes_no_storage_side_effect", async () =>
            {
                int reads = 0;
                var repository = Proxy.Create<ICdnRepository>((m, a) => m.Name switch
                {
                    "GetFileForDownloadAsync" => Task.FromResult<CdnStoredFile?>(new()
                    {
                        Id = 7,
                        ProductId = 20,
                        Module = "chat",
                        EntityId = 300,
                        FilePath = "synthetic-not-opened"
                    }),
                    "HasProductAccessAsync" => Task.FromResult(false),
                    _ => throw new InvalidOperationException("Unexpected repository call " + m.Name)
                });
                var storage = Proxy.Create<ICdnStorage>((m, a) =>
                {
                    reads++;
                    throw new InvalidOperationException("Unauthorized storage call");
                });
                var service = new CdnService(
                    Proxy.Forbid<IBillingService>(),
                    repository,
                    storage,
                    Proxy.Forbid<ICdnRealtimeNotifier>(),
                    new CdnEntityAuthorizer(Proxy.Forbid<IWorkItemAccessService>()));
                var result = await service.DownloadAsync(30, 7);
                Assert(!result.Succeeded && result.Value == null && reads == 0, "Foreign product returned bytes or called storage");
            });
        foreach (var module in new[] { "chat", "tickets", "tasks" })
            await Check("CDN_" + module + "_entity_denial_does_not_open_storage", async () =>
            {
                int reads = 0;
                var repository = Proxy.Create<ICdnRepository>((m, a) => m.Name switch
                {
                    "GetFileForDownloadAsync" => Task.FromResult<CdnStoredFile?>(new()
                    {
                        Id = 7,
                        ProductId = 20,
                        Module = module,
                        EntityId = 300,
                        FilePath = "synthetic-not-opened"
                    }),
                    "HasProductAccessAsync" => Task.FromResult(true),
                    _ => throw new InvalidOperationException("Unexpected repository call " + m.Name)
                });
                var access = Proxy.Create<IWorkItemAccessService>((m, a) => m.Name switch
                {
                    "GetChatGroupProductIdAsync" or "GetTaskProductIdAsync" or "GetSupportTicketProductIdAsync" => Task.FromResult<int?>(20),
                    "CanAccessChatGroupAsync" or "CanAccessTaskAsync" or "CanAccessSupportTicketAsync" => Task.FromResult(false),
                    _ => throw new InvalidOperationException("Unexpected access call " + m.Name)
                });
                var storage = Proxy.Create<ICdnStorage>((m, a) =>
                {
                    reads++;
                    throw new InvalidOperationException("Unauthorized storage call");
                });
                var service = new CdnService(Proxy.Forbid<IBillingService>(), repository, storage, Proxy.Forbid<ICdnRealtimeNotifier>(), new CdnEntityAuthorizer(access));
                var result = await service.DownloadAsync(30, 7);
                Assert(!result.Succeeded && result.Value == null && reads == 0, "Entity denial returned bytes or opened storage");
            });
        await Check("CDN_authorized_synthetic_chat_file_returns_fixture_bytes", async () =>
        {
            int reads = 0;
            var repository = Proxy.Create<ICdnRepository>((m, a) => m.Name switch
{
    "GetFileForDownloadAsync" => Task.FromResult<CdnStoredFile?>(new() { Id = 7, ProductId = 20, Module = "chat", EntityId = 300, FilePath = "fixture" }),
    "HasProductAccessAsync" => Task.FromResult(true),
    _ => throw new Exception(m.Name)
});
            var access = Proxy.Create<IWorkItemAccessService>((m, a) => m.Name switch
{
    "GetChatGroupProductIdAsync" => Task.FromResult<int?>(20),
    "CanAccessChatGroupAsync" => Task.FromResult(true),
    _ => throw new Exception(m.Name)
});
            var storage = Proxy.Create<ICdnStorage>((m, a) =>
            {
                if (m.Name != "ReadAsync")
                    throw new Exception(m.Name);
                reads++;
                return Task.FromResult<byte[]?>("synthetic"u8.ToArray());
            });
            var result = await new CdnService(
                Proxy.Forbid<IBillingService>(),
                repository,
                storage,
                Proxy.Forbid<ICdnRealtimeNotifier>(),
                new CdnEntityAuthorizer(access)).DownloadAsync(30, 7);
            Assert(result.Succeeded && result.Value!.Bytes.SequenceEqual("synthetic"u8.ToArray()) && reads == 1, "Authorized fixture compatibility failed");
        });
        await Check("Columns_cache_hit_rechecks_revoke_without_returning_cached_data", async () =>
        {
            bool allowed = true;
            int listReads = 0, checks = 0;
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var user = Proxy.Create<ICurrentUserService>((m, a) => m.Name == "get_IsAuthenticated" ? true : m.Name == "get_UserId" ? 30 : throw new Exception(m.Name));
            var repository = Proxy.Create<IProductColumnRepository>((m, a) => m.Name switch
{
    "HasProductAccessAsync" => Access(),
    "ListForUserAsync" => List(),
    _ => throw new Exception(m.Name)
});
            Task<bool> Access()
            {
                checks++;
                return Task.FromResult(allowed);
            }
            Task<(bool HasAccess, IReadOnlyCollection<ProductColumnDto> Columns)> List()
            {
                listReads++;
                return Task.FromResult((true, (IReadOnlyCollection<ProductColumnDto>)new[] { new ProductColumnDto { Id = 1, ProductId = 20 } }));
            }
            var service = new ProductColumnService(user, repository, Proxy.Forbid<IProductColumnRealtimeNotifier>(), cache);
            Assert((await service.ListAsync(20)).Succeeded, "Warmup failed");
            allowed = false;
            var result = await service.ListAsync(20);
            Assert(!result.Succeeded && result.Value == null && checks == 2 && listReads == 1, "Cached data survived revoke");
        });
        foreach (var operation in new[] { "list", "reset" })
            await Check("SaaS_system_user_management_" + operation + "_denies_before_global_repository", async () =>
            {
                var user = Proxy.Create<ICurrentUserService>((m, a) => m.Name == "get_IsAuthenticated" ? true : m.Name == "get_UserId" ? 30 : throw new Exception(m.Name));
                var entitlements = Proxy.Create<IEntitlementService>((m, a) => m.Name == "get_Mode" ? DeploymentMode.SaaS : throw new Exception(m.Name));
                var service = new UserManagementService(user, entitlements, Proxy.Forbid<IUserManagementRepository>(), Proxy.Forbid<IUserManagementEmailSender>());
                bool success = operation == "list" ? (await service.GetUsersAsync()).Succeeded : (await service.ResetPasswordAsync(999)).Succeeded;
                Assert(!success, "SaaS bypassed the enterprise management gate");
            });
        foreach (var scenario in new[] { "other-company", "same-company-other-product", "removed-member", "private-event" })
            await Check("Calendar_" + scenario + "_no_detail_no_realtime", async () =>
            {
                int detailReads = 0;
                var user = Proxy.Create<ICurrentUserService>((m, a) => m.Name == "get_IsAuthenticated" ? true : m.Name == "get_UserId" ? 30 : throw new Exception(m.Name));
                var access = Proxy.Create<IProductAccessService>((m, a) => m.Name == "HasAccessAsync"
                    ? Task.FromResult(scenario != "removed-member")
                    : throw new Exception(m.Name));
                var repository = Proxy.Create<ICalendarRepository>((m, a) => m.Name switch
{
    "GetEventProductIdAsync" => Task.FromResult<int?>(scenario.Contains("product") || scenario == "other-company" ? 21 : 20),
    "CanUserViewEventAsync" => Task.FromResult(false),
    "GetEventDetailAsync" => UnexpectedDetail(),
    _ => throw new Exception(m.Name)
});
                Task<CalendarEventDetailDto?> UnexpectedDetail()
                {
                    detailReads++;
                    throw new Exception("Unauthorized detail query");
                }
                var result = await new CalendarService(user, access, repository, InstallationTimeZone.Utc, Proxy.Forbid<ICalendarRealtimeNotifier>()).GetEventAsync(901, 20);
                Assert(!result.Succeeded && result.Value == null && detailReads == 0, "Calendar detail escaped scope/visibility checks");
            });
        foreach (var scenario in new[] { "foreign-linked-task", "foreign-entry-owner" })
            await Check("Clockwork_" + scenario + "_no_mutation", async () =>
            {
                int writes = 0;
                var user = Proxy.Create<ICurrentUserService>((m, a) => m.Name == "get_IsAuthenticated" ? true : m.Name == "get_UserId" ? 30 : throw new Exception(m.Name));
                var repository = Proxy.Create<ITimeEntryRepository>((m, a) => m.Name switch
{
    "HasProductAccessAsync" => Task.FromResult(true),
    "GetOwnershipAsync" => Task.FromResult(new TimeEntryOwnership(20, 999, 999, true)),
    "CreateTimeEntryAsync" or "UpdateTimeEntryAsync" or "DeleteTimeEntryAsync" => UnexpectedWrite(),
    _ => throw new Exception(m.Name)
});
                object UnexpectedWrite()
                {
                    writes++;
                    throw new Exception("Unauthorized write");
                }
                var work = Proxy.Create<IWorkItemAccessService>((m, a) => m.Name == "GetTaskProductIdAsync" ? Task.FromResult<int?>(21) : throw new Exception(m.Name));
                var service = new TimeEntryService(user, repository, work);
                bool success = scenario == "foreign-linked-task"
                    ? (await service.CreateTimeEntryAsync(new()
                    {
                        ProductId = 20,
                        TaskId = 901,
                        Task = "synthetic",
                        Category = "development",
                        Hours = 1,
                        Date = "2026-11-02",
                        StartTime = "09:00",
                        EndTime = "10:00"
                    })).Succeeded
                    : (await service.DeleteTimeEntryAsync(901)).Succeeded;
                Assert(!success && writes == 0, "Clockwork escaped linked-resource/owner guard");
            });
        foreach (var scope in new[] { "Product", "Department" })
            await Check("SQL_Audit_" + scope + "_untrusted_filter_stays_in_parameters", () =>
            {
                const string canary = "audit-canary' OR 'a'='a --";
                var type = typeof(AuditLogRepository);
                var nested = type.GetNestedType("AuditLogScope", BindingFlags.NonPublic)!;
                var query = new ProductAuditLogQuery { ProductId = 20, DepartmentId = 3, Search = canary, Action = canary, EntityType = canary };
                var where = (string)type.GetMethod("BuildWhereClause", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(
                    null,
                    new[] { (object)query, Enum.Parse(nested, scope) })!;
                var parameters = (DynamicParameters)type.GetMethod("BuildParameters", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(
                    null,
                    new object[] { query, InstallationTimeZone.Utc })!;
                Assert(
                    !where.Contains(canary)
                        && where.Contains("ProductId = @ProductId")
                        && parameters.Get<string>("SearchExact") == canary
                        && parameters.Get<string>("Action") == canary,
                    "Input crossed the SQL command-text boundary");
                Assert(scope == "Department" ? where.Contains("DepartmentId = @DepartmentId") : where.Contains("DepartmentId IS NULL"), "Scope predicate lost");
                return Task.CompletedTask;
            });
        foreach (var module in new[] { "chat", "tickets", "tasks" })
            foreach (var allowed in new[] { true, false })
                await Check($"Realtime_{module}_{(allowed ? "authorized" : "private_denied")}_upload_and_delete", async () =>
                {
                    var work = Proxy.Create<IWorkItemAccessService>((m, a) => m.Name.StartsWith("Get") ? Task.FromResult<int?>(20) : Task.FromResult(allowed));
                    using var provider = new ServiceCollection().AddSingleton(work).BuildServiceProvider();
                    var policy = new RealtimeGroupAuthorization(config, provider.GetRequiredService<IServiceScopeFactory>());
                    var envelope = new CdnRealtimeEvent(20, 7, module, 300, "fixture-private.pdf");
                    foreach (var method in new[] { "CdnFileUploaded", "CdnFileDeleted" })
                    {
                        var permitted = await policy.CanReceiveAsync(method, new(20, FileEvent: envelope), 30, default);
                        Assert(permitted == allowed, "Entity ACL decision changed");
                        Assert(!await policy.CanReceiveAsync(method, new(21, FileEvent: envelope), 30, default), "Mismatched product envelope admitted");
                    }
                });
        await Check("Realtime_missing_entity_and_unknown_module_fail_closed", async () =>
        {
            using var provider = new ServiceCollection().AddSingleton(Proxy.Forbid<IWorkItemAccessService>()).BuildServiceProvider();
            var policy = new RealtimeGroupAuthorization(config, provider.GetRequiredService<IServiceScopeFactory>());
            foreach (var envelope in new[] { new CdnRealtimeEvent(20, 7, "chat", null), new CdnRealtimeEvent(20, 7, "unknown", 300) })
                Assert(!await policy.CanReceiveAsync("CdnFileUploaded", new(20, FileEvent: envelope), 30, default), "Unbound metadata admitted");
        });
        // Structural SQL contract checks are explicitly NOT SQL Server acceptance tests.
        await Check("Membership_SQL_contract_covers_live_product_status_deleted_role_and_owner_exceptions", () =>
        {
            var sql = ProductMembershipAccess.EligibleMemberPredicate;
            foreach (var required in new[]
            {
                "p.Status = 1", "p.Owner_User_ID = @UserId", "p.Manager_User_ID = @UserId", "pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL", "ISNULL(pu.Status, 1) = 1",
                "pu.RoleId IS NULL OR pr.IsActive = 1"
            })
                Assert(sql.Contains(required), "Canonical predicate missing " + required);
            Assert(sql.StartsWith("(p.Status = 1 AND p.Deleted_At IS NULL AND ("), "Owner/manager bypassed product liveness");
            return Task.CompletedTask;
        });
        var backendRoot = FindBackendRoot();
        foreach (var file in new[]
        {
            "src/TaskRite.Api.Infrastructure/Cdn/CdnRepository.cs",
            "src/TaskRite.Api.Infrastructure/TimeEntries/TimeEntryRepository.cs",
            "src/TaskRite.Api.Infrastructure/ProductColumns/ProductColumnRepository.cs",
            "src/TaskRite.Api.Infrastructure/Products/ProductRepository.cs"
        })
            await Check("Repository_uses_canonical_access_" + Path.GetFileName(file), () =>
            {
                var source = File.ReadAllText(Path.Combine(backendRoot, file));
                Assert(source.Contains("ProductMembershipAccess.HasAccessAsync(connection, productId, userId"), "Repository still uses a separate membership decision");
                if (file.EndsWith("ProductColumnRepository.cs") || file.EndsWith("ProductRepository.cs"))
                    Assert(source.Contains("ProductMembershipAccess.EligibleMemberPredicate"), "Hydration/directory query omitted canonical predicate");
                return Task.CompletedTask;
            });

        Xunit.Assert.True(failed == 0, JsonSerializer.Serialize(results));
    }

    private static string FindBackendRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.csproj")))
                return directory.FullName;
        throw new InvalidOperationException("Backend source root not found for SQL contract checks.");
    }
}

public class Proxy : DispatchProxy
{
    public Func<MethodInfo, object?[]?, object?> Handler = null!;
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);

    public static T Create<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var p = DispatchProxy.Create<T, Proxy>();
        ((Proxy)(object)p).Handler = handler;
        return p;
    }

    public static T Forbid<T>() where T : class => Create<T>((m, a) => throw new InvalidOperationException("Unexpected side effect " + typeof(T).Name + "." + m.Name));
}

sealed class CapturingHub : IHubContext<GeneralHub>, IRealtimeNotifier, IHubClients, IClientProxy
{
    public string? GroupName;
    public string Method = "";
    public object? Payload;
    IHubClients IHubContext<GeneralHub>.Clients => this;
    IHubClients IRealtimeNotifier.Clients => this;
    IGroupManager IHubContext<GeneralHub>.Groups => throw new NotSupportedException();
    public IClientProxy All => throw new NotSupportedException();
    public IClientProxy AllExcept(IReadOnlyList<string> x) => throw new NotSupportedException();
    public IClientProxy Client(string x) => throw new NotSupportedException();
    public IClientProxy Clients(IReadOnlyList<string> x) => throw new NotSupportedException();

    public IClientProxy Group(string x)
    {
        GroupName = x;
        return this;
    }

    public IClientProxy GroupExcept(string x, IReadOnlyList<string> y) => throw new NotSupportedException();
    public IClientProxy Groups(IReadOnlyList<string> x) => throw new NotSupportedException();
    public IClientProxy User(string x) => throw new NotSupportedException();
    public IClientProxy Users(IReadOnlyList<string> x) => throw new NotSupportedException();

    public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
    {
        Method = method;
        Payload = args.FirstOrDefault();
        return Task.CompletedTask;
    }
}
