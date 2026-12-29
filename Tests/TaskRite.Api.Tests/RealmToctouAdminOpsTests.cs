using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.TimeEntries;
using TaskRite.Api.Application.TimeEntries.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Identity;
using TaskRite.Api.Middleware;
using Xunit;
using Proxy = TaskRite.Api.Tests.TenantRemediation.Proxy;

namespace TaskRite.Api.Tests;

public sealed class RealmToctouAdminOpsTests
{
    private static ClaimsPrincipal Principal(string role)
        => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "30"), new Claim(ClaimTypes.Role, role) }, "synthetic-validated-session"));

    private static ServiceProvider Provider(bool activeSession = true)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('x', 64),
            ["Jwt:Issuer"] = "synthetic-issuer",
            ["Jwt:Audience"] = "synthetic-audience"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddTaskRiteAuthentication(configuration);
        services.AddSingleton(Proxy.Create<IAuthSessionValidator>((m, a) => m.Name == "IsActiveAsync" ? Task.FromResult(activeSession) : Task.CompletedTask));
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("user", true, false)]
    [InlineData("admin", true, false)]
    [InlineData("system_admin", false, true)]
    [InlineData("unknown", false, false)]
    public async Task Central_policy_uses_realm_not_numeric_ID(string role, bool normal, bool admin)
    {
        await using var provider = Provider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var actor = Principal(role);
        Assert.Equal(normal, (await authorization.AuthorizeAsync(actor, null, IdentityRealm.NormalUserOnly)).Succeeded);
        Assert.Equal(admin, (await authorization.AuthorizeAsync(actor, null, IdentityRealm.SystemAdminOnly)).Succeeded);
        Assert.Equal(normal, new CurrentUserService(new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = actor } }).IsAuthenticated);
    }

    [Fact]
    public async Task Real_signed_synthetic_JWT_preserves_expiry_and_session_validation()
    {
        await using var provider = Provider(false);
        var options = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get("Bearer");
        var handler = new JwtSecurityTokenHandler();
        string Token(DateTime expiry, string role = "user") => handler.WriteToken(new JwtSecurityToken("synthetic-issuer", "synthetic-audience",
            new[] { new Claim(ClaimTypes.NameIdentifier, "30"), new Claim(ClaimTypes.Role, role), new Claim("sid", Guid.NewGuid().ToString()) },
            DateTime.UtcNow.AddMinutes(-10), expiry, new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('x', 64))), SecurityAlgorithms.HmacSha256)));
        Assert.Throws<SecurityTokenExpiredException>(() => handler.ValidateToken(Token(DateTime.UtcNow.AddMinutes(-1)), options.TokenValidationParameters, out _));
        var principal = handler.ValidateToken(Token(DateTime.UtcNow.AddMinutes(5)), options.TokenValidationParameters, out _);
        var http = new DefaultHttpContext { RequestServices = provider };
        var context = new TokenValidatedContext(http, new AuthenticationScheme("Bearer", null, typeof(JwtBearerHandler)), options) { Principal = principal };
        await options.Events.OnTokenValidated(context);
        Assert.NotNull(context.Result?.Failure); // revoked session denies a correctly signed JWT
        await using var active = Provider(true);
        var activeOptions = active.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get("Bearer");
        foreach (var role in new[] { "user", "system_admin" })
        {
            var actor = handler.ValidateToken(Token(DateTime.UtcNow.AddMinutes(5), role), activeOptions.TokenValidationParameters, out _);
            var validation = new TokenValidatedContext(
                new DefaultHttpContext { RequestServices = active },
                new AuthenticationScheme("Bearer", null, typeof(JwtBearerHandler)),
                activeOptions)
            { Principal = actor };
            await activeOptions.Events.OnTokenValidated(validation);
            Assert.Null(validation.Result?.Failure);
            var authorization = active.GetRequiredService<IAuthorizationService>();
            Assert.Equal(role == "user", (await authorization.AuthorizeAsync(actor, null, IdentityRealm.NormalUserOnly)).Succeeded);
            Assert.Equal(role == "system_admin", (await authorization.AuthorizeAsync(actor, null, IdentityRealm.SystemAdminOnly)).Succeeded);
        }
    }

    [Fact]
    public async Task Admin_collision_denied_before_customer_repository()
    {
        var current = new CurrentUserService(new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = Principal("system_admin") } });
        var result = await new TimeEntryService(current, Proxy.Forbid<ITimeEntryRepository>(), Proxy.Forbid<IWorkItemAccessService>())
            .GetTimeEntriesAsync(20, "2026-11-01", "2026-11-02", null, null);
        Assert.False(result.Succeeded);
        Assert.Null(result.Value);
        Assert.Equal(0, current.UserId);
    }

    [Fact]
    public async Task MVC_inventory_excludes_AdminOps_and_applies_realm_without_closing_public_protocols()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers(options => options.Conventions.Add(new IdentityRealmConvention()))
            .AddApplicationPart(typeof(TasksController).Assembly);
        using var provider = services.BuildServiceProvider();
        var actions = provider.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
        Assert.DoesNotContain(actions, x => x.ControllerName == "AdminOverview" || x.AttributeRouteInfo?.Template?.StartsWith("api/admin/overview") == true);
        Assert.Contains(actions, x => x.ControllerName == "AdminAuth" && x.ActionName == "Login");
        await using var authorizationProvider = Provider();
        foreach (var action in actions)
        {
            var metadata = action.ControllerTypeInfo.GetCustomAttributes(true).Concat(action.MethodInfo.GetCustomAttributes(true)).ToArray();
            var authorized = metadata.OfType<IAuthorizeData>().ToArray();
            if (authorized.Length == 0 || metadata.OfType<IAllowAnonymous>().Any())
                continue;
            var expected = authorized.Any(x => (x.Roles ?? "").Split(',').Contains("system_admin")) ? IdentityRealm.SystemAdminOnly : IdentityRealm.NormalUserOnly;
            Assert.Contains(action.FilterDescriptors, x => x.Filter is AuthorizeFilter f && f.AuthorizeData?.Any(a => a.Policy == expected) == true);
            var all = authorized.Concat(action.FilterDescriptors.Select(x => x.Filter).OfType<AuthorizeFilter>().SelectMany(x => x.AuthorizeData ?? Array.Empty<IAuthorizeData>()));
            var combined = await AuthorizationPolicy.CombineAsync(authorizationProvider.GetRequiredService<IAuthorizationPolicyProvider>(), all);
            Assert.NotNull(combined);
            var authorizationService = authorizationProvider.GetRequiredService<IAuthorizationService>();
            Assert.Equal(expected == IdentityRealm.SystemAdminOnly, (await authorizationService.AuthorizeAsync(Principal("system_admin"), null, combined!)).Succeeded);
        }
        // Swagger consumes this action registry; a removed controller cannot produce its operation.
    }

    private static ICurrentUserService User()
        => Proxy.Create<ICurrentUserService>((m, a) => m.Name == "get_IsAuthenticated" ? true : m.Name == "get_UserId" ? 30 : throw new Exception(m.Name));

    private static UpdateTimeEntryDto Update() => new() { Task = "synthetic", Category = "development", Hours = 1, Date = "2026-11-02", StartTime = "09:00", EndTime = "10:00" };

    [Theory]
    [InlineData("revoked")]
    [InlineData("foreign-product")]
    [InlineData("foreign-owner")]
    [InlineData("zero-rows")]
    [InlineData("authorized")]
    [InlineData("inactive-role")]
    [InlineData("inactive-product")]
    [InlineData("missing-task")]
    [InlineData("deleted-task")]
    [InlineData("foreign-task")]
    public async Task Clockwork_atomic_contract_denies_without_modeled_write(string scenario)
    {
        int writes = 0;
        bool revoked = false;
        var repository = Proxy.Create<ITimeEntryRepository>((m, a) => m.Name switch
        {
            "GetOwnershipAsync" => Task.FromResult(new TimeEntryOwnership(20, scenario == "foreign-owner" ? 99 : 30, scenario == "foreign-owner" ? 99 : 30, true)),
            "HasProductAccessAsync" => Task.FromResult(!revoked),
            "UpdateTimeEntryAsync" => Atomic(a!),
            _ => throw new Exception(m.Name)
        });
        Task<bool> Atomic(object?[] a)
        {
            if (scenario == "revoked")
                revoked = true; // after service admission, before repository's authoritative fence
            bool allowed = !revoked && (int)a[2]! == 30 && (int)a[3]! == 20 && scenario == "authorized";
            if (allowed)
                writes++;
            return Task.FromResult(allowed);
        }
        var result = await new TimeEntryService(User(), repository, Proxy.Forbid<IWorkItemAccessService>()).UpdateTimeEntryAsync(901, Update());
        Assert.Equal(scenario == "authorized", result.Succeeded);
        Assert.Equal(scenario == "authorized" ? 1 : 0, writes);
    }

    [Fact]
    public async Task Modeled_mutation_lock_precedes_revoke_then_future_mutation_denies()
    {
        var gate = new SemaphoreSlim(1);
        bool revoked = false;
        int writes = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = Proxy.Create<ITimeEntryRepository>((m, a) => m.Name switch
        {
            "GetOwnershipAsync" => Task.FromResult(new TimeEntryOwnership(20, 30, 30, true)),
            "HasProductAccessAsync" => Task.FromResult(!revoked),
            "UpdateTimeEntryAsync" => Atomic(),
            _ => throw new Exception(m.Name)
        });
        async Task<bool> Atomic()
        {
            await gate.WaitAsync();
            try
            {
                if (revoked)
                    return false;
                entered.SetResult();
                await release.Task;
                writes++;
                return true;
            }
            finally
            {
                gate.Release();
            }
        }
        async Task Revoke()
        {
            await gate.WaitAsync();
            try
            {
                revoked = true;
            }
            finally
            {
                gate.Release();
            }
        }
        var service = new TimeEntryService(User(), repository, Proxy.Forbid<IWorkItemAccessService>());
        var mutation = service.UpdateTimeEntryAsync(901, Update());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var revoke = Revoke();
        Assert.False(revoke.IsCompleted);
        release.SetResult();
        Assert.True((await mutation).Succeeded);
        await revoke;
        Assert.True(revoked);
        Assert.Equal(1, writes);
        Assert.False((await service.UpdateTimeEntryAsync(901, Update())).Succeeded);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("delete")]
    [InlineData("reorder")]
    public async Task Column_atomic_denial_does_not_notify_or_report_success(string operation)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var repository = Proxy.Create<IProductColumnRepository>((m, a) => m.Name switch
        {
            "HasProductAccessAsync" => Task.FromResult(true),
            "GetProductIdAsync" => Task.FromResult<int?>(20),
            "CountActiveAsync" => Task.FromResult(1),
            "CreateAsync" => Task.FromResult((0, (ProductColumnDto?)null)),
            "UpdateAsync" => Task.FromResult<ProductColumnDto?>(null),
            "DeleteAsync" => Task.FromResult(new ProductColumnDeleteOutcome(ProductColumnDeleteStatus.Denied)),
            "ReorderAsync" => Task.FromResult<ProductColumnReorderResult?>(null),
            _ => throw new Exception(m.Name)
        });
        var service = new ProductColumnService(User(), repository, Proxy.Forbid<IProductColumnRealtimeNotifier>(), cache);
        bool success = operation switch
        {
            "create" => (await service.CreateAsync(new() { ProductId = 20, ColumnName = "fixture", ColumnLabel = "Fixture" })).Succeeded,
            "update" => (await service.UpdateAsync(1, new() { ColumnLabel = "Fixture", Status = "todo" })).Succeeded,
            "delete" => (await service.DeleteAsync(1)).Succeeded,
            _ => (await service.ReorderAsync(new() { ColumnOrders = new() { new() { ColumnId = 1, Order = 0 } } })).Succeeded
        };
        Assert.False(success); // notifier throws on ANY call, and zero-row paths must never call it
    }

    [Fact]
    public void SQL_transaction_contract_covers_actor_owner_task_scope_and_reorder_product()
    {
        var root = Root();
        var time = File.ReadAllText(Path.Combine(root, "src/TaskRite.Api.Infrastructure/TimeEntries/TimeEntryRepository.cs"));
        var columns = File.ReadAllText(Path.Combine(root, "src/TaskRite.Api.Infrastructure/ProductColumns/ProductColumnRepository.cs"));
        foreach (var source in new[] { time, columns })
        {
            SourceText.Contains("BeginLockingTransactionAsync", source);
            SourceText.Contains("ProductMutationAccess.AuthorizeAsync", source);
            SourceText.Contains("rows!=1", source);
        }
        SourceText.Contains("(DeveloperId=@UserId OR CreatedBy=@UserId)", time);
        SourceText.Contains("ProductMutationAccess.TaskAsync", time);
        SourceText.Contains("WHERE Id=@Id AND ProductId=@ProductId AND IsDeleted=0", columns);
        SourceText.Contains("columns.Count!=items.Count", columns);
        SourceText.Contains("UPDLOCK,HOLDLOCK", columns);
        SourceText.Contains("affected!=1", columns);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("delete")]
    [InlineData("reorder")]
    public async Task Authorized_column_operations_still_succeed_and_notify_only_after_repository_success(string operation)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        int notifications = 0;
        var notifier = Proxy.Create<IProductColumnRealtimeNotifier>((m, a) =>
        {
            notifications++;
            return Task.CompletedTask;
        });
        var repository = Proxy.Create<IProductColumnRepository>((m, a) => m.Name switch
        {
            "HasProductAccessAsync" => Task.FromResult(true),
            "GetProductIdAsync" => Task.FromResult<int?>(20),
            "CountActiveAsync" => Task.FromResult(1),
            "CreateAsync" => Task.FromResult((1, (ProductColumnDto?)new ProductColumnDto { Id = 1, ProductId = 20 })),
            "UpdateAsync" => Task.FromResult<ProductColumnDto?>(new() { Id = 1, ProductId = 20 }),
            "DeleteAsync" => Task.FromResult(new ProductColumnDeleteOutcome(ProductColumnDeleteStatus.Deleted, new(1, 20, null, [], []))),
            "ReorderAsync" => Task.FromResult<ProductColumnReorderResult?>(new() { ProductId = 20 }),
            _ => throw new Exception(m.Name)
        });
        var service = new ProductColumnService(User(), repository, notifier, cache);
        bool success = operation switch
        {
            "create" => (await service.CreateAsync(new() { ProductId = 20, ColumnName = "fixture", ColumnLabel = "Fixture" })).Succeeded,
            "update" => (await service.UpdateAsync(1, new() { ColumnLabel = "Fixture", Status = "todo" })).Succeeded,
            "delete" => (await service.DeleteAsync(1)).Succeeded,
            _ => (await service.ReorderAsync(new() { ColumnOrders = new() { new() { ColumnId = 1, Order = 0 } } })).Succeeded
        };
        Assert.True(success);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task Column_modeled_lock_orders_revoke_and_failure_never_notifies()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var gate = new SemaphoreSlim(1);
        bool revoked = false;
        int writes = 0, notifications = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ProductColumnDto?> Atomic()
        {
            await gate.WaitAsync();
            try
            {
                if (revoked)
                    return null;
                entered.TrySetResult();
                await release.Task;
                writes++;
                return new() { Id = 1, ProductId = 20 };
            }
            finally
            {
                gate.Release();
            }
        }
        async Task Revoke()
        {
            await gate.WaitAsync();
            try
            {
                revoked = true;
            }
            finally
            {
                gate.Release();
            }
        }
        var repository = Proxy.Create<IProductColumnRepository>((m, a) => m.Name switch
        {
            "GetProductIdAsync" => Task.FromResult<int?>(20),
            "HasProductAccessAsync" => Task.FromResult(!revoked),
            "UpdateAsync" => Atomic(),
            _ => throw new Exception(m.Name)
        });
        var notifier = Proxy.Create<IProductColumnRealtimeNotifier>((m, a) =>
        {
            notifications++;
            return Task.CompletedTask;
        });
        var service = new ProductColumnService(User(), repository, notifier, cache);
        var mutation = service.UpdateAsync(1, new() { Status = "todo" });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var revoke = Revoke();
        Assert.False(revoke.IsCompleted);
        release.SetResult();
        Assert.True((await mutation).Succeeded);
        await revoke;
        Assert.False((await service.UpdateAsync(1, new() { Status = "todo" })).Succeeded);
        Assert.Equal(1, writes);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task Repository_failure_is_not_success_and_does_not_publish()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var repository = Proxy.Create<IProductColumnRepository>((m, a) => m.Name switch
        {
            "GetProductIdAsync" => Task.FromResult<int?>(20),
            "HasProductAccessAsync" => Task.FromResult(true),
            "UpdateAsync" => Task.FromException<ProductColumnDto?>(new InvalidOperationException("synthetic transaction rollback")),
            _ => throw new Exception(m.Name)
        });
        var service = new ProductColumnService(User(), repository, Proxy.Forbid<IProductColumnRealtimeNotifier>(), cache);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(1, new() { Status = "todo" }));
    }

    [Fact]
    public async Task Retired_API_returns_gone_without_auth_repository_or_downstream_handler()
    {
        int calls = 0;
        var middleware = new RetiredApiRoutesMiddleware(_ =>
        {
            calls++;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/admin/overview";
        await middleware.InvokeAsync(context);
        Assert.Equal(410, context.Response.StatusCode);
        Assert.Equal(0, calls);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        var normal = new DefaultHttpContext();
        normal.Request.Path = "/health/live";
        await middleware.InvokeAsync(normal);
        Assert.Equal(1, calls);
        var pipeline = File.ReadAllText(Path.Combine(Root(), "Extensions/PipelineExtensions.cs"));
        var retiredRoutes = pipeline.IndexOf("UseMiddleware<RetiredApiRoutesMiddleware>", StringComparison.Ordinal);
        Assert.True(retiredRoutes >= 0);
        Assert.True(retiredRoutes < pipeline.IndexOf("app.UseAuthentication()", StringComparison.Ordinal));
    }

    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "TaskRite.Api.csproj")))
                return d.FullName;
        throw new Exception("Source root missing");
    }
}
