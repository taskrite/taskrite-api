using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class MobileAuthAndTaskIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _fixture;

    public MobileAuthAndTaskIntegrationTests(SqlServerIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task SelfServeRegistration_CreatesAccountWorkspaceAndVerificationEmail()
    {
        await using var mailFixture = await MailFixture.CreateAsync(_fixture);
        await using var referenceData = await MobileTaskManagementFixture.CreateAsync(_fixture);
        var host = new MobileIntegrationTestHost(_fixture);
        var auth = host.CreateAuthService();
        var runKey = "it_register_" + Guid.NewGuid().ToString("N")[..10];

        try
        {
            var result = await auth.RegisterAsync(new RegisterRequest
            {
                Username = $"{runKey}_owner",
                Email = $"{runKey}_owner@example.test",
                Password = "TaskRite.Register.2026!",
                Name = "Register",
                Surname = "Owner",
                AccountName = $"{runKey} account",
                WorkspaceName = $"{runKey} workspace"
            });

            Assert.True(result.Succeeded, result.Message);
            Assert.True(result.Value!.UserId > 0);
            Assert.True(result.Value.AccountId > 0);
            Assert.True(result.Value.ProductId > 0);
            Assert.Single(host.EmailSink.VerificationMessages);

            await using var connection = await _fixture.OpenConnectionAsync();
            var persisted = await connection.QuerySingleAsync<RegistrationPersistenceProbe>(@"
                SELECT
                    u.IsEmailVerified,
                    CAST(CASE WHEN u.EmailVerificationToken IS NULL THEN 0 ELSE 1 END AS bit) AS HasVerificationToken,
                    CAST(CASE WHEN u.EmailVerificationTokenExpiry IS NULL THEN 0 ELSE 1 END AS bit) AS HasVerificationTokenExpiry,
                    (SELECT COUNT(1) FROM dbo.Accounts WHERE Id = @AccountId AND OwnerUserId = @UserId) AS AccountCount,
                    (SELECT COUNT(1) FROM dbo.Subscriptions WHERE AccountId = @AccountId AND Status = 'active') AS SubscriptionCount,
                    (SELECT COUNT(1) FROM dbo.Products WHERE ID = @ProductId AND AccountId = @AccountId) AS ProductCount,
                    (SELECT COUNT(1) FROM dbo.Product_Users WHERE Product_ID = @ProductId AND User_ID = @UserId AND RoleId = 1) AS ProductUserCount,
                    (SELECT COUNT(1) FROM dbo.ProductColumns WHERE ProductId = @ProductId AND IsDefault = 1 AND IsDeleted = 0) AS DefaultColumnCount
                FROM dbo.Users u
                WHERE u.ID = @UserId;",
                new { result.Value.UserId, result.Value.AccountId, result.Value.ProductId });

            Assert.False(persisted.IsEmailVerified);
            Assert.True(persisted.HasVerificationToken);
            Assert.True(persisted.HasVerificationTokenExpiry);
            Assert.Equal(1, persisted.AccountCount);
            Assert.Equal(1, persisted.SubscriptionCount);
            Assert.Equal(1, persisted.ProductCount);
            Assert.Equal(1, persisted.ProductUserCount);
            Assert.Equal(4, persisted.DefaultColumnCount);
        }
        finally
        {
            await DeleteRegisteredUserAsync(runKey);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task LoginOtpRefreshRotationAndLogout_UsesCapturedTestEmailWithoutBypass()
    {
        await using var mailFixture = await MailFixture.CreateAsync(_fixture);
        await using var data = await MobileTaskManagementFixture.CreateAsync(_fixture);
        var host = new MobileIntegrationTestHost(_fixture);
        var auth = host.CreateAuthService();

        var challenge = await auth.LoginAsync(new LoginRequest
        {
            Username = data.UserAUsername,
            Password = data.Password
        }, "127.0.0.10");

        Assert.True(challenge.Succeeded, challenge.Message);
        Assert.False(string.IsNullOrWhiteSpace(challenge.Value!.TempToken));
        Assert.Single(host.EmailSink.LoginOtpMessages);

        var firstLogin = await auth.VerifyLoginOtpAsync(new VerifyLoginOtpRequest
        {
            TempToken = challenge.Value.TempToken,
            Code = host.EmailSink.LastLoginOtpCode!
        }, "127.0.0.10");

        Assert.True(firstLogin.Succeeded, firstLogin.Message);
        Assert.False(string.IsNullOrWhiteSpace(firstLogin.Value!.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(firstLogin.Value.RefreshToken));

        var replay = await auth.VerifyLoginOtpAsync(new VerifyLoginOtpRequest
        {
            TempToken = challenge.Value.TempToken,
            Code = host.EmailSink.LastLoginOtpCode!
        }, "127.0.0.10");
        Assert.False(replay.Succeeded);
        Assert.Equal(OperationErrorType.Unauthorized, replay.ErrorType);

        var rotated = await auth.RefreshTokenAsync(new RefreshTokenRequest
        {
            RefreshToken = firstLogin.Value.RefreshToken
        }, "127.0.0.10");

        Assert.True(rotated.Succeeded, rotated.Message);
        Assert.False(string.IsNullOrWhiteSpace(rotated.Value!.RefreshToken));
        Assert.NotEqual(firstLogin.Value.RefreshToken, rotated.Value.RefreshToken);

        var reused = await auth.RefreshTokenAsync(new RefreshTokenRequest
        {
            RefreshToken = firstLogin.Value.RefreshToken
        }, "127.0.0.10");

        Assert.False(reused.Succeeded);
        Assert.Equal(OperationErrorType.Unauthorized, reused.ErrorType);

        var logout = await auth.LogoutAsync(data.UserAId, new RefreshTokenRequest
        {
            RefreshToken = rotated.Value.RefreshToken
        });

        Assert.True(logout.Succeeded, logout.Message);
        Assert.True(await data.IsRefreshTokenRevokedAsync(rotated.Value.RefreshToken!));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task TaskManagementCoreFlow_PersistsMutationsAndPublishesRealtimeEvents()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(_fixture);
        var host = new MobileIntegrationTestHost(_fixture);
        var tasks = host.CreateTasks();

        var list = await tasks.List.GetTasksAsync(data.ProductAId, currentSprintOnly: false, data.UserAId);
        Assert.True(list.Succeeded, list.Message);
        Assert.Contains(list.Value!, task => task.Id == data.ExistingTaskId);

        var detail = await tasks.Detail.GetTaskAsync(data.ExistingTaskId, data.UserAId);
        Assert.True(detail.Succeeded, detail.Message);
        Assert.Equal(data.ProductAId, detail.Value!.ProductId);
        Assert.NotEmpty(detail.Value.Comments);

        var create = await tasks.Command.CreateTaskAsync(new CreateTaskRequest
        {
            ProductId = data.ProductAId,
            ProductColumnId = data.TodoColumnId,
            Title = $"{data.RunKey}-created-from-mobile-test",
            Description = "Created by mobile integration test",
            Priority = "high",
            Assignee = "Mobile User A",
            AssigneeId = data.UserAId,
            AssigneePrincipalId = data.UserAPrincipalId,
            Tags = new[] { "mobile", "integration" }
        }, data.UserAId);

        Assert.True(create.Succeeded, create.Message);
        var createdTaskId = create.Value!.id;
        Assert.Contains("TaskCreated", host.Hub.Clients.Proxy.Methods);

        var comment = await tasks.Comments.AddCommentAsync(createdTaskId, data.UserAId, new AddCommentRequest
        {
            Author = "Mobile User A",
            Text = "Comment from mobile integration test"
        });

        Assert.True(comment.Succeeded, comment.Message);
        Assert.Equal(1, await data.CountTaskCommentsAsync(createdTaskId));
        Assert.Contains("TaskCommentAdded", host.Hub.Clients.Proxy.Methods);

        var subtask = await tasks.SubTasks.CreateAsync(createdTaskId, data.UserAId, new AddSubTaskRequest
        {
            Title = "Subtask from mobile integration test"
        });

        Assert.True(subtask.Succeeded, subtask.Message);
        Assert.Equal(1, await data.CountSubTasksAsync(createdTaskId));
        Assert.Contains("TaskSubTaskCreated", host.Hub.Clients.Proxy.Methods);

        var toggle = await tasks.SubTasks.UpdateAsync(createdTaskId, subtask.Value!.Id, data.UserAId, new UpdateSubTaskRequest
        {
            Title = "Subtask from mobile integration test",
            IsCompleted = true
        });

        Assert.True(toggle.Succeeded, toggle.Message);
        Assert.Contains("TaskSubTaskUpdated", host.Hub.Clients.Proxy.Methods);

        var update = await tasks.Command.UpdateTaskAsync(createdTaskId, new UpdateTaskRequest
        {
            ProductColumnId = data.DoneColumnId,
            Title = $"{data.RunKey}-updated-from-mobile-test",
            Description = "Updated by mobile integration test",
            Priority = "medium",
            Assignee = "Mobile User A",
            AssigneeId = data.UserAId,
            AssigneePrincipalId = data.UserAPrincipalId,
            Tags = new[] { "mobile", "updated" }
        }, data.UserAId);

        Assert.True(update.Succeeded, update.Message);
        Assert.Contains("TaskUpdated", host.Hub.Clients.Proxy.Methods);
        Assert.True(await data.CountTaskHistoryAsync(createdTaskId) >= 2);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task TaskManagementCrossTenantAccess_IsDenied()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(_fixture);
        var host = new MobileIntegrationTestHost(_fixture);
        var tasks = host.CreateTasks();

        var foreignList = await tasks.List.GetTasksAsync(data.ProductAId, currentSprintOnly: false, data.OutsiderUserId);
        Assert.False(foreignList.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, foreignList.ErrorType);

        var foreignDetail = await tasks.Detail.GetTaskAsync(data.ExistingTaskId, data.OutsiderUserId);
        Assert.False(foreignDetail.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, foreignDetail.ErrorType);

        var foreignComment = await tasks.Comments.AddCommentAsync(data.ExistingTaskId, data.OutsiderUserId, new AddCommentRequest
        {
            Author = "Outsider",
            Text = "should not persist"
        });

        Assert.False(foreignComment.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, foreignComment.ErrorType);
        Assert.Equal(1, await data.CountTaskCommentsAsync(data.ExistingTaskId));
    }

    private async Task DeleteRegisteredUserAsync(string runKey)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        var userIds = (await connection.QueryAsync<int>(
            "SELECT ID FROM dbo.Users WHERE Username LIKE @Prefix",
            new { Prefix = $"{runKey}%" })).ToArray();
        var accountIds = (await connection.QueryAsync<int>(
            "SELECT Id FROM dbo.Accounts WHERE Slug LIKE @Prefix",
            new { Prefix = $"{runKey}%" })).ToArray();
        var productIds = accountIds.Length == 0
            ? Array.Empty<int>()
            : (await connection.QueryAsync<int>(
                "SELECT ID FROM dbo.Products WHERE AccountId IN @AccountIds",
                new { AccountIds = accountIds })).ToArray();

        if (productIds.Length > 0)
        {
            // Tasks created through endpoints are not all tracked by the seed fixture.
            await connection.ExecuteAsync("""
                DELETE a
                FROM dbo.TaskAttachments a
                JOIN dbo.Tasks t ON t.Id=a.TaskId
                WHERE t.ProductId IN @Ids
                """, new { Ids = productIds });
            await connection.ExecuteAsync("""
                DELETE a
                FROM dbo.TaskComments a
                JOIN dbo.Tasks t ON t.Id=a.TaskId
                WHERE t.ProductId IN @Ids
                """, new { Ids = productIds });
            await connection.ExecuteAsync("""
                DELETE a
                FROM dbo.TaskSubTasks a
                JOIN dbo.Tasks t ON t.Id=a.TaskId
                WHERE t.ProductId IN @Ids
                """, new { Ids = productIds });
            await connection.ExecuteAsync("""
                DELETE a
                FROM dbo.Task_History a
                JOIN dbo.Tasks t ON t.Id=a.Task_ID
                WHERE t.ProductId IN @Ids
                """, new { Ids = productIds });
            await connection.ExecuteAsync("""
                DELETE a
                FROM dbo.TaskSprintAssignments a
                JOIN dbo.Tasks t ON t.Id=a.TaskId
                WHERE t.ProductId IN @Ids
                """, new { Ids = productIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Tasks WHERE ProductId IN @Ids", new { Ids = productIds });
            await connection.ExecuteAsync("DELETE FROM dbo.ProductColumns WHERE ProductId IN @Ids", new { Ids = productIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Product_Users WHERE Product_ID IN @Ids", new { Ids = productIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Products WHERE ID IN @Ids", new { Ids = productIds });
        }

        if (accountIds.Length > 0)
        {
            await connection.ExecuteAsync("DELETE FROM dbo.Subscriptions WHERE AccountId IN @Ids", new { Ids = accountIds });
            await connection.ExecuteAsync("DELETE FROM dbo.AccountUsers WHERE AccountId IN @Ids", new { Ids = accountIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Accounts WHERE Id IN @Ids", new { Ids = accountIds });
        }

        if (userIds.Length > 0)
        {
            await connection.ExecuteAsync(
                "DELETE dbo.EmailDeliveryAttempts WHERE Kind='verification' AND EntityId IN @Ids",
                new { Ids = userIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Principals WHERE User_ID IN @Ids", new { Ids = userIds });
            await connection.ExecuteAsync("DELETE FROM dbo.User_Profiles WHERE User_ID IN @Ids", new { Ids = userIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Users WHERE ID IN @Ids", new { Ids = userIds });
        }
    }
}

internal sealed class RegistrationPersistenceProbe
{
    public bool IsEmailVerified { get; set; }
    public bool HasVerificationToken { get; set; }
    public bool HasVerificationTokenExpiry { get; set; }
    public int AccountCount { get; set; }
    public int SubscriptionCount { get; set; }
    public int ProductCount { get; set; }
    public int ProductUserCount { get; set; }
    public int DefaultColumnCount { get; set; }
}

internal sealed class MobileIntegrationTestHost
{
    private readonly SqlServerIntegrationFixture _fixture;
    private readonly IConfiguration _configuration;

    public MobileIntegrationTestHost(SqlServerIntegrationFixture fixture)
    {
        _fixture = fixture;
        _configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _fixture.ConnectionString,
                ["Jwt:SecretKey"] = "01234567890123456789012345678901234567890123456789",
                ["Jwt:Issuer"] = "TaskRite.Api.IntegrationTests",
                ["Jwt:Audience"] = "TaskRite.Mobile.IntegrationTests",
                ["Auth:LoginOtp:ActiveKeyId"] = "mobile-synthetic",
                ["Auth:LoginOtp:Keys:mobile-synthetic"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["App:FrontendBaseUrl"] = "https://web.example.test"
            })
            .Build();

        EmailSink = new RecordingAuthEmailSender();
        Hub = new RecordingHubContext<GeneralHub>();
    }

    public RecordingAuthEmailSender EmailSink { get; }
    public RecordingHubContext<GeneralHub> Hub { get; }

    public AuthService CreateAuthService()
    {
        return new AuthService(
            new AuthRepository(_configuration, rateLimiter: new AllowAllRateLimiter()),
            EmailSink,
            new AllowAllRateLimiter(),
            new JwtTokenService(_configuration),
            new FakeEntitlementService(),
            _configuration,
            new SqlEmailDeliveryTracker(_configuration));
    }

    public TaskServices CreateTasks()
    {
        return new TaskServices(
            new TaskListQueryService(_configuration, NullLogger<TaskListQueryService>.Instance),
            new TaskDetailQueryService(_configuration, NullLogger<TaskDetailQueryService>.Instance),
            new TaskCommandService(_configuration, Hub, NullLogger<TaskCommandService>.Instance),
            new TaskCommentService(_configuration, Hub, NullLogger<TaskCommentService>.Instance),
            new TaskSubTaskService(_configuration, Hub, NullLogger<TaskSubTaskService>.Instance));
    }
}

internal sealed record TaskServices(
    TaskListQueryService List,
    TaskDetailQueryService Detail,
    TaskCommandService Command,
    TaskCommentService Comments,
    TaskSubTaskService SubTasks);

internal sealed class RecordingAuthEmailSender : IAuthEmailSender
{
    public List<(string ToEmail, string Code)> LoginOtpMessages { get; } = new();
    public List<(string ToEmail, string VerificationUrl)> VerificationMessages { get; } = new();
    public string? LastLoginOtpCode => LoginOtpMessages.LastOrDefault().Code;

    public Task SendLoginOtpAsync(
        AuthSmtpSettings settings,
        string toEmail,
        string displayName,
        string code,
        CancellationToken cancellationToken = default)
    {
        LoginOtpMessages.Add((toEmail, code));
        return Task.CompletedTask;
    }

    public Task SendEmailVerificationAsync(
        AuthSmtpSettings settings,
        string toEmail,
        string displayName,
        string verificationUrl,
        CancellationToken cancellationToken = default)
    {
        VerificationMessages.Add((toEmail, verificationUrl));
        return Task.CompletedTask;
    }

    public Task SendWelcomeAsync(
        AuthSmtpSettings settings,
        string toEmail,
        string displayName,
        string accountName,
        string workspaceName,
        bool hasWorkspace,
        CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

internal sealed class AllowAllRateLimiter : IDistributedRateLimiter
{
    public Task<RateLimitDecision> CheckAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        int permitLimit,
        TimeSpan window,
        CancellationToken cancellationToken = default)
        => Task.FromResult(RateLimitDecision.Allowed(policyName, "integration-test"));

    public Task<RateLimitDecision> ConsumeAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        int permitLimit,
        TimeSpan window,
        CancellationToken cancellationToken = default)
        => Task.FromResult(RateLimitDecision.Allowed(policyName, "integration-test"));

    public Task ClearAsync(string policyName, IEnumerable<RateLimitDimension> dimensions, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

internal sealed class FakeEntitlementService : IEntitlementService
{
    public DeploymentMode Mode => DeploymentMode.SaaS;
    public bool IsEntitlementAvailable => true;
    public IReadOnlyCollection<string> GetFeatures() => Array.Empty<string>();
    public IReadOnlyDictionary<string, int?> GetLimits() => new Dictionary<string, int?>();
    public int? GetLimit(string metricKey) => null;
    public bool HasFeature(string feature) => true;
    public EntitlementCheckResult CheckFeature(string? feature) => EntitlementCheckResult.Allowed();
}
