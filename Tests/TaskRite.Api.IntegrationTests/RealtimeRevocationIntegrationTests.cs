using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.UserProfiles;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Departments;
using TaskRite.Api.Infrastructure.Identity;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Tasks;
using TaskRite.Api.Infrastructure.UserProfiles;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[CollectionDefinition("Realtime", DisableParallelization = true)]
public sealed class RealtimeCollection { }

[Collection("Realtime")]
[Trait("Category", "Realtime")]
public sealed class RealtimeRevocationIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _sql;
    public RealtimeRevocationIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    [Fact]
    public async Task Product_remove_revokes_three_tabs_and_reconnect_but_preserves_other_product_and_tenant()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        await using var tab1 = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await using var tab2 = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await using var tab3 = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await using var allowed = await host.ConnectAsync(d.ManagerAUserId, d.ManagerAUsername);
        await using var tenantB = await host.ConnectAsync(d.OutsiderBUserId, d.OutsiderBUsername);
        foreach (var tab in new[] { tab1, tab2, tab3 })
        {
            await tab.InvokeAsync("JoinProductGroup", d.ProductAId);
            await tab.InvokeAsync("JoinGroup", d.GroupAId);
        }
        await tab1.InvokeAsync("JoinProductGroup", d.ProductBId);
        await tab1.InvokeAsync("JoinGroup", d.GroupBId);
        await allowed.InvokeAsync("JoinProductGroup", d.ProductAId);
        await tenantB.InvokeAsync("JoinProductGroup", d.ProductBId);
        var removed = await host.ProductService().SoftDeleteTeamMemberAsync(d.ProductAId, d.MemberAUserId);
        Assert.True(removed.Succeeded);
        foreach (var target in new[] { "TaskCreated", "TaskUpdated" })
        {
            var marker = Guid.NewGuid().ToString("N");
            await host.Hub.Clients.Group($"product_{d.ProductAId}").SendAsync(target, new { marker, title = "private task" });
            foreach (var tab in new[] { tab1, tab2, tab3 })
            {
                await host.BarrierAsync(tab, marker);
                Assert.False(tab.Has(target, marker));
            }
            await host.BarrierAsync(allowed, marker);
            Assert.True(allowed.Has(target, marker));
        }
        var chatMarker = Guid.NewGuid().ToString("N");
        await host.Hub.Clients.Group($"group_{d.GroupAId}").SendAsync("ReceiveMessage", new { marker = chatMarker, text = "private chat" });
        foreach (var tab in new[] { tab1, tab2, tab3 })
        {
            await host.BarrierAsync(tab, chatMarker);
            Assert.False(tab.Has("ReceiveMessage", chatMarker));
        }
        var other = Guid.NewGuid().ToString("N");
        await host.Hub.Clients.Group($"product_{d.ProductBId}").SendAsync("TaskCreated", new { marker = other });
        await host.Hub.Clients.Group($"group_{d.GroupBId}").SendAsync("ReceiveMessage", new { marker = other });
        await host.BarrierAsync(tab1, other);
        await host.BarrierAsync(tenantB, other);
        Assert.True(tab1.Has("TaskCreated", other));
        Assert.True(tab1.Has("ReceiveMessage", other));
        Assert.True(tenantB.Has("TaskCreated", other));
        await using var reconnect = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reconnect.InvokeAsync("JoinProductGroup", d.ProductAId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reconnect.InvokeAsync("JoinGroup", d.GroupAId));
        await reconnect.InvokeAsync("JoinProductGroup", d.ProductBId);
    }

    [Fact]
    public async Task Chat_remove_revokes_all_tabs_but_keeps_other_chat_product_and_presence_online()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        var tabs = new List<WireClient>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var tab = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
                tabs.Add(tab);
                await tab.InvokeAsync("JoinGroup", d.GroupAId);
                await tab.InvokeAsync("JoinGroup", d.GroupBId);
                await tab.InvokeAsync("JoinProductGroup", d.ProductAId);
            }
            await using var remaining = await host.ConnectAsync(d.ManagerAUserId, d.ManagerAUsername);
            await remaining.InvokeAsync("JoinGroup", d.GroupAId);
            var removed = await host.Chat().RemoveMember(new() { GroupId = d.GroupAId, UserId = d.MemberAUserId });
            Assert.IsType<OkObjectResult>(removed);
            var marker = Guid.NewGuid().ToString("N");
            await host.Hub.Clients.Group($"group_{d.GroupAId}").SendAsync("ReceiveMessage", new { marker });
            foreach (var tab in tabs)
            {
                await host.BarrierAsync(tab, marker);
                Assert.False(tab.Has("ReceiveMessage", marker));
            }
            await host.BarrierAsync(remaining, marker);
            Assert.True(remaining.Has("ReceiveMessage", marker));
            await host.Hub.Clients.Group($"group_{d.GroupBId}").SendAsync("ReceiveMessage", new { marker });
            await host.Hub.Clients.Group($"product_{d.ProductAId}").SendAsync("TaskUpdated", new { marker });
            foreach (var tab in tabs)
            {
                await host.BarrierAsync(tab, marker + "b");
                Assert.True(tab.Has("ReceiveMessage", marker));
                Assert.True(tab.Has("TaskUpdated", marker));
            }
            await tabs[0].DisposeAsync();
            var snapshot = host.Presence.Snapshot(new[] { (d.MemberAUserId, d.MemberAUsername, "Online", 0L) });
            Assert.True(snapshot.Users.Single().IsOnline);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tabs[1].InvokeAsync("JoinGroup", d.GroupAId));
        }
        finally
        {
            foreach (var tab in tabs)
                await tab.DisposeAsync();
        }
    }

    [Fact]
    public async Task Join_and_publish_wait_behind_membership_commit_and_cannot_restore_stale_access()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        await using var tab = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await tab.InvokeAsync("JoinProductGroup", d.ProductAId);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoke = host.Revoker.RevokeProductAsync(d.ProductAId, d.MemberAUserId, async () =>
        {
            entered.SetResult();
            await release.Task;
            return await new ProductMemberRepository(host.Configuration).SoftDeleteTeamMemberAsync(d.ProductAId, d.MemberAUserId);
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var join = tab.InvokeAsync("JoinProductGroup", d.ProductAId);
        var marker = Guid.NewGuid().ToString("N");
        var publish = host.Hub.Clients.Group($"product_{d.ProductAId}").SendAsync("TaskCreated", new { marker });
        await Task.Delay(100);
        Assert.False(publish.IsCompleted);
        release.SetResult();
        Assert.True(await revoke);
        await publish;
        await Assert.ThrowsAsync<InvalidOperationException>(() => join);
        await host.BarrierAsync(tab, marker);
        Assert.False(tab.Has("TaskCreated", marker));
    }

    [Fact]
    public async Task Cancel_after_commit_does_not_skip_group_cleanup()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        await using var tab = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await tab.InvokeAsync("JoinProductGroup", d.ProductAId);
        using var canceled = new CancellationTokenSource();
        await host.Revoker.RevokeProductAsync(d.ProductAId, d.MemberAUserId, async () =>
        {
            var removed = await new ProductMemberRepository(host.Configuration).SoftDeleteTeamMemberAsync(d.ProductAId, d.MemberAUserId);
            canceled.Cancel();
            return removed;
        }, canceled.Token);
        var marker = Guid.NewGuid().ToString("N");
        await host.Hub.Clients.Group($"product_{d.ProductAId}").SendAsync("TaskCreated", new { marker });
        await host.BarrierAsync(tab, marker);
        Assert.False(tab.Has("TaskCreated", marker));
    }

    [Fact]
    public async Task Same_database_second_SaaS_instance_is_rejected_and_lost_lease_fails_closed()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        await using var second = new RealtimeSingleInstanceLease(host.Configuration);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.StartAsync(CancellationToken.None));
        await host.Lease.DisposeAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Hub.Clients.Group($"product_{host.Data.ProductAId}").SendAsync(
            "TaskCreated",
            new { secret = "must not send" }));
    }

    [Fact]
    public async Task Removed_chat_member_cannot_receive_call_scope_or_direct_owner_payloads()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        await using var tab = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await tab.InvokeAsync("JoinGroup", d.GroupAId);
        await using var connection = await _sql.OpenConnectionAsync();
        var account = await connection.ExecuteScalarAsync<int>(
            "SELECT AccountId FROM dbo.Products WHERE ID=@Id",
            new { Id = d.ProductAId });
        var callGroup = CallRegistry.Group(account, d.ProductAId, d.MemberAUserId);
        await host.Hub.Groups.AddToGroupAsync(tab.Id, callGroup);
        var before = Guid.NewGuid();
        var beforeView = new CallView(
            before,
            d.GroupAId,
            d.ProductAId,
            account,
            d.ManagerAUserId,
            [],
            "Connected",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            true,
            1);
        await host.Hub.Clients.GroupExcept(callGroup, Array.Empty<string>()).SendAsync("CallState", beforeView);
        await host.BarrierAsync(tab, before.ToString());
        Assert.True(tab.Has("CallState", before.ToString()));
        await host.Chat().RemoveMember(new() { GroupId = d.GroupAId, UserId = d.MemberAUserId });
        var after = Guid.NewGuid();
        var afterView = beforeView with { Id = after };
        await host.Hub.Clients.GroupExcept(callGroup, Array.Empty<string>()).SendAsync("CallState", afterView);
        await host.Hub.Clients.Client(tab.Id).SendAsync("CallState", afterView);
        await host.BarrierAsync(tab, after.ToString());
        Assert.False(tab.Has("CallState", after.ToString()));
    }

    [Fact]
    public async Task Canceled_caller_does_not_poison_instance_lease_and_Enterprise_needs_no_lease()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Lease.EnsureAsync(canceled.Token));
        await host.Lease.EnsureAsync(CancellationToken.None);
        var enterprise = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Deployment:Mode"] = "Enterprise" })
            .Build();
        await using var lease = new RealtimeSingleInstanceLease(enterprise);
        await lease.StartAsync(CancellationToken.None);
        await lease.EnsureAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Owner_membership_cannot_be_removed_while_owner_access_still_exists()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var result = await host.ProductService().SoftDeleteTeamMemberAsync(host.Data.ProductAId, host.Data.ManagerAUserId);
        Assert.False(result.Succeeded);
        await using var connection = await _sql.OpenConnectionAsync();
        Assert.Equal(
            0,
            await connection.ExecuteScalarAsync<int>(
                "SELECT IS_DELETED FROM dbo.Product_Users WHERE Product_ID=@Product AND User_ID=@User",
                new { Product = host.Data.ProductAId, User = host.Data.ManagerAUserId }));
    }

    [Fact]
    public async Task Disconnect_cleans_connection_and_preserves_other_tab_presence_revision()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        await using var first = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await using var second = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await first.InvokeAsync("JoinGroup", d.GroupAId);
        await second.InvokeAsync("JoinGroup", d.GroupAId);
        var before = host.Presence.Revision;
        await first.DisposeAsync();
        await Task.Delay(100);
        Assert.Equal(before, host.Presence.Revision);
        Assert.True(host.Presence.Snapshot(new[] { (d.MemberAUserId, d.MemberAUsername, "Online", 0L) }).Users.Single().IsOnline);
        await second.DisposeAsync();
        for (var i = 0; i < 50 && host.Presence.Revision == before; i++)
            await Task.Delay(20);
        Assert.True(host.Presence.Revision > before);
        Assert.False(host.Presence.Snapshot(new[] { (d.MemberAUserId, d.MemberAUsername, "Online", 0L) }).Users.Single().IsOnline);
    }
}

internal sealed class RealtimeHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private RealtimeHost(WebApplication app, TenantIsolationSqlFixture data)
    {
        _app = app;
        Data = data;
    }

    public TenantIsolationSqlFixture Data { get; }
    public IConfiguration Configuration => _app.Configuration;
    public IHubContext<GeneralHub> Hub => _app.Services.GetRequiredService<IHubContext<GeneralHub>>();
    public IRealtimeMembershipRevoker Revoker => _app.Services.GetRequiredService<IRealtimeMembershipRevoker>();
    public ChatPresenceRegistry Presence => _app.Services.GetRequiredService<ChatPresenceRegistry>();
    public RealtimeSingleInstanceLease Lease => _app.Services.GetRequiredService<RealtimeSingleInstanceLease>();
    private Uri Address => new(_app.Urls.Single());

    public static async Task<RealtimeHost> CreateAsync(
        SqlServerIntegrationFixture sql,
        bool accounts = false,
        bool departments = false,
        string mode = "SaaS",
        bool profiles = false,
        ICdnStorage? files = null)
    {
        var data = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using (var connection = await sql.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("""
                INSERT dbo.Product_Users(Product_ID,User_ID,RoleId,IS_DELETED)
                VALUES(@Product,@User,5,0);
                INSERT dbo.ChatGroupMembers(GroupId,UserId,IsAdmin)
                VALUES(@Group,@User,0)
                """, new { Product = data.ProductBId, User = data.MemberAUserId, Group = data.GroupBId });
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing",
            ContentRootPath = AppContext.BaseDirectory
        });
        // Keep local acceptance independent of copied appsettings/AllowedHosts and operator environment.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = sql.ConnectionString,
            ["Deployment:Mode"] = mode,
            ["Jwt:SecretKey"] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            ["Jwt:Issuer"] = "taskrite-tests",
            ["Jwt:Audience"] = "taskrite-tests"
        });
        builder.Services.AddTaskRiteAuthentication(builder.Configuration);
        builder.Services.AddMemoryCache();
        builder.Services.AddSignalR(o => { o.AddFilter<SessionAuthorizationHubFilter>(); });
        builder.Services.AddSingleton<IAuthSessionValidator, AuthSessionValidator>();
        builder.Services.AddSingleton<ChatPresenceRegistry>();
        builder.Services.AddScoped<IProductAccessService, ProductAccessService>();
        builder.Services.AddSingleton<ChatPresenceStore>();
        builder.Services.AddSingleton<ChatPresenceBroadcaster>();
        builder.Services.AddSingleton<TaskRiteMetrics>();
        builder.Services.AddSingleton<IUserDisplayInfoProvider, UserDisplayInfoProvider>();
        builder.Services.AddSingleton<IRealtimeGroupAuthorization, RealtimeGroupAuthorization>();
        builder.Services.AddSingleton<RealtimeSingleInstanceLease>();
        builder.Services.AddSingleton<IRealtimeTopologyGuard>(sp => sp.GetRequiredService<RealtimeSingleInstanceLease>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RealtimeSingleInstanceLease>());
        builder.Services.AddSingleton<RevocableHubLifetimeManager>();
        builder.Services.AddSingleton<HubLifetimeManager<GeneralHub>>(sp => sp.GetRequiredService<RevocableHubLifetimeManager>());
        builder.Services.AddSingleton<IRealtimeMembershipRevoker>(sp => sp.GetRequiredService<RevocableHubLifetimeManager>());
        if (accounts)
        {
            builder.Services.AddControllers().ConfigureApplicationPartManager(manager =>
            {
                manager.FeatureProviders.Clear();
                manager.FeatureProviders.Add(new WorkspaceAccountControllerFeature());
            });
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            builder.Services.AddScoped<IWorkspaceAccountRepository, WorkspaceAccountRepository>();
            builder.Services.AddOptions<DistributedRateLimitOptions>();
            builder.Services.AddSingleton<IRateLimitClock, SystemRateLimitClock>();
            builder.Services.AddScoped<IRateLimitCounterStore, SqlRateLimitCounterStore>();
            builder.Services.AddScoped<IDistributedRateLimiter, DistributedRateLimiter>();
        }
        if (departments)
        {
            builder.Services.AddControllers().ConfigureApplicationPartManager(manager =>
            {
                manager.FeatureProviders.Clear();
                manager.FeatureProviders.Add(new DepartmentControllerFeature());
            });
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            builder.Services.AddScoped<IProductAccessService, ProductAccessService>();
            builder.Services.AddScoped<IDepartmentRepository, DepartmentRepository>();
            builder.Services.AddScoped<IDepartmentCategoryRepository, DepartmentCategoryRepository>();
            builder.Services.AddScoped<IDepartmentMemberRepository, DepartmentMemberRepository>();
            builder.Services.AddScoped<DepartmentAccessGuard>();
            builder.Services.AddScoped<IDepartmentService, DepartmentService>();
            builder.Services.AddScoped<IDepartmentMemberService, DepartmentMemberService>();
            builder.Services.AddSingleton<IAuditLogService, AuditSink>();
            builder.Services.AddSingleton<IEntitlementService, TestSaasEntitlement>();
            builder.Services.AddScoped<IBillingRepository, BillingRepository>();
            builder.Services.AddScoped<IBillingService, BillingService>();
        }
        if (profiles)
        {
            builder.Services.AddTaskRiteControllers().AddApplicationPart(typeof(TaskEffectivePermissionsController).Assembly);
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            builder.Services.AddScoped<IProductAccessService, ProductAccessService>();
            builder.Services.AddScoped<IUserProfileRepository, UserProfileRepository>();
            if (files is not null)
            {
                builder.Services.AddScoped<ICdnRepository, CdnRepository>();
                builder.Services.AddScoped<ICdnService>(sp => new CdnService(
                    null!,
                    sp.GetRequiredService<ICdnRepository>(),
                    files,
                    null!,
                    new CdnEntityAuthorizer(sp.GetRequiredService<IWorkItemAccessService>())));
            }
            builder.Services.AddScoped<IUserProfileService, UserProfileService>();
            builder.Services.AddScoped<IChatConversationService, ChatConversationService>();
            builder.Services.AddScoped<IChatConversationPreferenceService, ChatConversationPreferenceService>();
            builder.Services.AddScoped<IChatGroupService, ChatGroupService>();
            builder.Services.AddScoped<IChatGroupActivityService, ChatGroupActivityService>();
            builder.Services.AddScoped<IChatMessageService, ChatMessageService>();
            builder.Services.AddScoped<IChatMessageSender, ChatMessageSender>();
            builder.Services.AddScoped<IChatMessagePinService, ChatMessagePinService>();
            builder.Services.AddScoped<IChatMessageSearchService, ChatMessageSearchService>();
            builder.Services.AddScoped<IChatReactionService, ChatReactionService>();
            builder.Services.AddScoped<IChatPollService, ChatPollService>();
            builder.Services.AddScoped<IChatTaskShareService, ChatTaskShareService>();
            builder.Services.AddScoped<IChatSupportTicketShareService, ChatSupportTicketShareService>();
            builder.Services.AddScoped<IWorkItemAccessService, WorkItemAccessService>();
            builder.Services.AddScoped<IChatMutationRepository, ChatMutationRepository>();
            builder.Services.AddScoped<IChatQueryRepository, ChatQueryRepository>();
            builder.Services.AddScoped<IChatReactionRepository, ChatReactionRepository>();
            builder.Services.AddScoped<IChatPollRepository, ChatPollRepository>();
            builder.Services.AddSingleton<IRealtimeNotifier, GeneralHubRealtimeNotifier>();
            builder.Services.AddScoped<ITaskEffectivePermissionsService, TaskEffectivePermissionsService>();
            builder.Services.AddSingleton<INotificationDispatcher, RecordingNotificationDispatcher>();
        }
        var app = builder.Build();
        app.UseAuthentication();
        app.UseMiddleware<AccountScopeMiddleware>();
        app.UseAuthorization();
        if (accounts || departments || profiles)
            app.MapControllers();
        app.MapHub<GeneralHub>("/generalHub", options => options.CloseOnAuthenticationExpiration = true);
        var authenticatedSessionProbe = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        app.MapGet("/session-private", () => "authenticated").RequireAuthorization(authenticatedSessionProbe);
        app.MapPost("/session-logout", async (HttpContext context, IAuthSessionValidator sessions) =>
        {
            await sessions.RevokeAsync(context.User);
            return Results.NoContent();
        }).RequireAuthorization(authenticatedSessionProbe);
        app.MapPost("/api/products", async (HttpContext context, ProductCreateDto dto) =>
        {
            var user = new TestUser(int.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
            var billingRepo = new BillingRepository(app.Configuration, new HttpContextAccessor { HttpContext = context });
            var billing = new BillingService(user, new TestSaasEntitlement(), billingRepo, app.Configuration);
            var access = new ProductAccessService(app.Configuration);
            var service = new ProductService(
                user,
                new ProductRepository(app.Configuration, NullLogger<ProductRepository>.Instance),
                new ProductMemberRepository(app.Configuration),
                new AuditSink(),
                billing,
                app.Configuration,
                app.Services.GetRequiredService<IRealtimeMembershipRevoker>());
            var result = await service.CreateAsync(dto);
            return result.Succeeded
                ? Results.Ok(result.Value)
                : Results.Json(new { message = result.Message }, statusCode: result.ErrorType == OperationErrorType.Conflict ? 409 : 403);
        }).RequireAuthorization();
        await app.StartAsync();
        return new(app, data);
    }

    public async Task<WireClient> ConnectAsync(int id, string username)
    {
        var session = await CreateSessionAsync(id, username);
        return await ConnectTokenAsync(session.Access);
    }

    public async Task<(string Access, string Refresh, Guid Session)> CreateSessionAsync(int id, string username)
    {
        var refresh = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        var session = await new AuthRepository(Configuration).CreateRefreshTokenAsync(
            id,
            new RefreshTokenFingerprintPolicy(Configuration).ForWrite(refresh),
            DateTime.Now.AddDays(7),
            "fixture");
        return (new JwtTokenService(Configuration).GenerateAccessToken(id, username, "user", session), refresh, session);
    }

    public Task<WireClient> ConnectTokenAsync(string token) => WireClient.ConnectAsync(Address, token);

    public HttpClient Http(string token)
    {
        var client = new HttpClient { BaseAddress = Address };
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    public async Task BarrierAsync(WireClient client, string marker)
    {
        await Hub.Clients.Client(client.Id).SendAsync("Barrier", new { marker });
        await client.WaitForAsync("Barrier", marker);
    }

    public ProductService ProductService()
    {
        return new(
            new TestUser(Data.ManagerAUserId),
            new ProductRepository(Configuration, NullLogger<ProductRepository>.Instance),
            new ProductMemberRepository(Configuration),
            new AuditSink(),
            null!,
            Configuration,
            Revoker);
    }

    public ProductInvitationService InvitationService(
        IProductNotificationService notifications,
        IEmailDeliveryTracker delivery,
        IDistributedRateLimiter limiter)
    {
        return new(
            new TestUser(Data.ManagerAUserId),
            new ProductInvitationRepository(Configuration),
            new ProductRepository(Configuration, NullLogger<ProductRepository>.Instance),
            new ProductMemberRepository(Configuration),
            notifications,
            new AuditSink(),
            null!,
            Configuration,
            delivery,
            limiter,
            NullLogger<ProductInvitationService>.Instance);
    }

    public ChatController Chat() => ChatServiceTestHost.Compose(
        Configuration,
        new GeneralHubRealtimeNotifier(Hub),
        new RecordingNotificationDispatcher(),
        new ProductAccessService(Configuration),
        Data.ManagerAUserId,
        Data.ManagerAUsername,
        Revoker);

    public async ValueTask DisposeAsync()
    {
        var connectionString = Configuration.GetConnectionString("Default");
        await _app.StopAsync();
        await _app.DisposeAsync();
        await using var connection = new SqlConnection(connectionString);
        await connection.ExecuteAsync(
            "DELETE dbo.RefreshTokens WHERE UserId IN @ids",
            new { ids = new[] { Data.MemberAUserId, Data.ManagerAUserId, Data.ViewerAUserId, Data.OutsiderBUserId } });
        await Data.DisposeAsync();
    }

    private sealed record TestUser(int UserId) : ICurrentUserService
    {
        public bool IsAuthenticated => true;
    }

    private sealed class TestSaasEntitlement : IEntitlementService
    {
        public DeploymentMode Mode => DeploymentMode.SaaS;
        public bool IsEntitlementAvailable => true;
        public IReadOnlyCollection<string> GetFeatures() => Array.Empty<string>();
        public IReadOnlyDictionary<string, int?> GetLimits() => new Dictionary<string, int?>();
        public int? GetLimit(string key) => null;
        public bool HasFeature(string feature) => false;
        public EntitlementCheckResult CheckFeature(string? feature) => EntitlementCheckResult.Denied("fixture");
    }

    private sealed class AuditSink : IAuditLogService
    {
        public Task RecordAsync(AuditLogEntryRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<OperationResult<PagedAuditLogResultDto>> GetProductAuditLogsAsync(
            ProductAuditLogQuery query,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<OperationResult<PagedAuditLogResultDto>> GetDepartmentAuditLogsAsync(
            ProductAuditLogQuery query,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<OperationResult<ProductAuditLogDetailDto>> GetAuditLogDetailAsync(
            int productId,
            long auditLogId,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<OperationResult<ProductAuditLogDetailDto>> GetDepartmentAuditLogDetailAsync(
            int productId,
            int departmentId,
            long auditLogId,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}

internal sealed class WireClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentQueue<JsonElement> _events = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private Task? _reader;
    private int _sequence, _disposed;
    public string Id { get; private set; } = "";

    public static async Task<WireClient> ConnectAsync(Uri address, string token)
    {
        var client = new WireClient();
        using var http = new HttpClient { BaseAddress = address };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await http.PostAsync("generalHub/negotiate?negotiateVersion=1", new StringContent(""));
        response.EnsureSuccessStatusCode();
        using var negotiation = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.Id = negotiation.RootElement.GetProperty("connectionId").GetString()!;
        var connectionToken = negotiation.RootElement.GetProperty("connectionToken").GetString()!;
        client._socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        await client._socket.ConnectAsync(
            new UriBuilder(address) { Scheme = "ws", Path = "/generalHub", Query = "id=" + Uri.EscapeDataString(connectionToken) }.Uri,
            CancellationToken.None);
        await client.WriteAsync(new { protocol = "json", version = 1 });
        client._reader = client.ReadAsync();
        return client;
    }

    public async Task InvokeAsync(string target, params object[] arguments)
    {
        var id = Interlocked.Increment(ref _sequence).ToString();
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        await WriteAsync(new { type = 1, invocationId = id, target, arguments });
        var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (result.TryGetProperty("error", out var error))
            throw new InvalidOperationException("Hub invocation rejected: " + target + ": " + error.GetString());
    }

    public bool Has(string target, string marker)
        => _events.Any(item => item.TryGetProperty("target", out var name)
            && name.GetString() == target
            && item.GetProperty("arguments").GetRawText().Contains(marker, StringComparison.Ordinal));

    public async Task WaitForAsync(string target, string marker)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!Has(target, marker))
            await Task.Delay(10, timeout.Token);
    }

    public Task WaitForClosedAsync() => _reader!.WaitAsync(TimeSpan.FromSeconds(5));

    private async Task WriteAsync(object value)
    {
        await _send.WaitAsync();
        try
        {
            await _socket.SendAsync(
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + '\u001e'),
                WebSocketMessageType.Text,
                true,
                CancellationToken.None);
        }
        finally
        {
            _send.Release();
        }
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[8192];
        var pending = new StringBuilder();
        try
        {
            while (_socket.State == WebSocketState.Open)
            {
                var result = await _socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
                pending.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                var text = pending.ToString();
                int separator;
                while ((separator = text.IndexOf('\u001e')) >= 0)
                {
                    using var document = JsonDocument.Parse(text[..separator]);
                    var item = document.RootElement.Clone();
                    text = text[(separator + 1)..];
                    if (item.TryGetProperty("type", out var type)
                        && type.GetInt32() == 3
                        && item.TryGetProperty("invocationId", out var invocation)
                        && _pending.TryRemove(invocation.GetString()!, out var completion))
                        completion.TrySetResult(item);
                    else
                        _events.Enqueue(item);
                }
                pending.Clear();
                pending.Append(text);
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _socket.Abort();
        _socket.Dispose();
        if (_reader != null)
            await _reader.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

internal sealed class DepartmentControllerFeature : IApplicationFeatureProvider<ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        => feature.Controllers.Add(IntrospectionExtensions.GetTypeInfo(typeof(DepartmentsController)));
}
