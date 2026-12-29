using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.Security.RateLimiting;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "Email")]
public sealed class EmailReliabilityIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Unknown_provider_acceptance_stays_pending_and_registration_is_not_replayed()
    {
        await using var f = await MailFixture.CreateAsync(_sql);
        var request = f.Request();
        f.Mail.Failure = "unknown";
        var result = await f.Auth.RegisterAsync(request);
        Assert.True(result.Succeeded);
        Assert.Equal("pending", result.Value!.VerificationDeliveryStatus);
        Assert.False((await f.Auth.RegisterAsync(request)).Succeeded);
        Assert.Single(f.Mail.Messages);
    }

    private readonly SqlServerIntegrationFixture _sql;
    public EmailReliabilityIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    [Theory]
    [InlineData("smtp")]
    [InlineData("timeout")]
    public async Task Registration_commits_before_mail_failure_and_can_retry_without_duplicate_registration(string failure)
    {
        await using var f = await MailFixture.CreateAsync(_sql);
        var request = f.Request();
        f.Mail.Failure = failure;
        f.Mail.BeforeSend = async () =>
        {
            await using var c = await _sql.OpenConnectionAsync();
            Assert.Equal(
                1,
                await c.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT COUNT(*) FROM dbo.Users WHERE Username=@name",
                    new { name = request.Username },
                    commandTimeout: 2)));
            Assert.Equal(1, await c.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT COUNT(*)
                FROM dbo.Accounts a
                JOIN dbo.Users u ON u.ID=a.OwnerUserId
                WHERE u.Username=@name
                """, new { name = request.Username }, commandTimeout: 2)));
        };
        var result = await f.Auth.RegisterAsync(request);
        Assert.True(result.Succeeded);
        Assert.Equal("failed", result.Value!.VerificationDeliveryStatus);
        Assert.Equal("failed", await f.Tracker.StatusAsync("verification", result.Value.UserId));
        Assert.False((await f.Auth.RegisterAsync(request)).Succeeded);
        await f.AllowRetryAsync("verification", result.Value.UserId);
        f.Mail.Failure = null;
        var retry = await f.Auth.ResendVerificationAsync(new() { Username = request.Username }, "fixture");
        Assert.True(retry.Succeeded);
        Assert.Equal("sent", await f.Tracker.StatusAsync("verification", result.Value.UserId));
        var originalLink = Regex.Match(f.Mail.Messages[0].Body, @"verify-email\?token=([A-Za-z0-9_%\-]+)").Value;
        Assert.NotEmpty(originalLink);
        Assert.Contains(originalLink, f.Mail.Messages[1].Body); // A still-valid link is reused.
        await using var connection = await _sql.OpenConnectionAsync();
        var token = await connection.ExecuteScalarAsync<string>(
            "SELECT EmailVerificationToken FROM dbo.Users WHERE ID=@id",
            new { id = result.Value.UserId });
        Assert.True((await f.Auth.VerifyEmailAsync(token!)).Succeeded);
        Assert.False((await f.Auth.VerifyEmailAsync(token!)).Succeeded);
        Assert.Equal(
            1,
            await connection.ExecuteScalarAsync<int>(
                "SELECT IsEmailVerified FROM dbo.Users WHERE ID=@id",
                new { id = result.Value.UserId }));
    }

    [Fact]
    public async Task Expired_verification_link_is_replaced_and_old_link_cannot_verify()
    {
        await using var f = await MailFixture.CreateAsync(_sql);
        var request = f.Request();
        var registered = await f.Auth.RegisterAsync(request);
        Assert.True(registered.Succeeded);
        await using var c = await _sql.OpenConnectionAsync();
        var old = await c.ExecuteScalarAsync<string>(
            "SELECT EmailVerificationToken FROM dbo.Users WHERE ID=@id",
            new { id = registered.Value!.UserId });
        await c.ExecuteAsync(
            "UPDATE dbo.Users SET EmailVerificationTokenExpiry=DATEADD(minute,-1,GETDATE()) WHERE ID=@id",
            new { id = registered.Value.UserId });
        Assert.False((await f.Auth.VerifyEmailAsync(old!)).Succeeded);
        await f.AllowRetryAsync("verification", registered.Value.UserId);
        Assert.True((await f.Auth.ResendVerificationAsync(new() { Username = request.Username }, "fixture")).Succeeded);
        var next = await c.ExecuteScalarAsync<string>(
            "SELECT EmailVerificationToken FROM dbo.Users WHERE ID=@id",
            new { id = registered.Value.UserId });
        Assert.NotEqual(old, next);
        Assert.False((await f.Auth.VerifyEmailAsync(old!)).Succeeded);
        Assert.True((await f.Auth.VerifyEmailAsync(next!)).Succeeded);
    }

    [Fact]
    public async Task Concurrent_duplicate_registration_creates_one_owner_and_workspace()
    {
        await using var f = await MailFixture.CreateAsync(_sql);
        var first = f.Request();
        var second = new RegisterRequest
        {
            Username = first.Username,
            Email = first.Email,
            Password = first.Password,
            WorkspaceName = first.WorkspaceName,
            Name = first.Name,
            Surname = first.Surname
        };
        var results = await Task.WhenAll(f.Auth.RegisterAsync(first), f.Auth.RegisterAsync(second));
        Assert.Single(results.Where(x => x.Succeeded));
        Assert.Single(results.Where(x => x.ErrorType == OperationErrorType.Conflict));
        await using var c = await _sql.OpenConnectionAsync();
        Assert.Equal(
            1,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE Username=@name", new { name = first.Username }));
    }

    [Fact]
    public async Task Invitation_failure_is_recorded_and_same_pending_post_resends_existing_token_after_cooldown()
    {
        await using var f = await MailFixture.CreateAsync(_sql);
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var service = host.InvitationService(
            new ProductNotificationService(new RecordingNotificationDispatcher(), f.Dispatcher, host.Configuration),
            f.Tracker,
            f.Limiter);
        await using var c = await _sql.OpenConnectionAsync();
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = host.Data.MemberAUserId });
        var dto = new InvitationCreateDto { product_id = host.Data.ProductAId, invited_email = email! };
        var id = 0;
        try
        {
            f.Mail.Failure = "smtp";
            var first = await service.CreateInvitationAsync(dto);
            Assert.True(first.Succeeded);
            id = first.Value!.invitation.id;
            Assert.Equal("failed", first.Value.deliveryStatus);
            Assert.DoesNotContain("sent", first.Value.message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(
                "failed",
                (await service.GetInvitationsAsync(host.Data.ProductAId)).Value!.invitations.Single(i => i.id == id).deliveryStatus);
            var token = await c.ExecuteScalarAsync<string>(
                "SELECT Invite_Token FROM dbo.Product_Invitations WHERE Invitation_ID=@id",
                new { id });
            Assert.Equal(OperationErrorType.TooManyRequests, (await service.CreateInvitationAsync(dto)).ErrorType);
            await f.AllowRetryAsync("invitation", id);
            f.Mail.Failure = null;
            var resent = await service.CreateInvitationAsync(dto);
            Assert.True(resent.Succeeded);
            Assert.Equal(id, resent.Value!.invitation.id);
            Assert.Equal("sent", resent.Value.deliveryStatus);
            Assert.Equal(
                token,
                await c.ExecuteScalarAsync<string>("SELECT Invite_Token FROM dbo.Product_Invitations WHERE Invitation_ID=@id", new { id }));
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.Product_Invitations
                WHERE Product_ID=@product AND Invited_Email=@email AND Status=0
                """, new { product = host.Data.ProductAId, email }));
            Assert.Equal(2, f.Mail.Messages.Count);
        }
        finally
        {
            if (id != 0)
                await c.ExecuteAsync("""
                    DELETE dbo.EmailDeliveryAttempts
                    WHERE Kind='invitation' AND EntityId=@id;
                    DELETE dbo.Product_Invitations
                    WHERE Invitation_ID=@id
                    """, new { id });
        }
    }

    [Fact]
    public async Task Queued_delivery_is_not_sent_until_consumer_runs_and_replay_or_stale_attempt_does_not_resend()
    {
        await using var f = await MailFixture.CreateAsync(_sql);
        var id = await f.CreatePendingUserAsync();
        var attempt = (await f.Tracker.BeginAsync("verification", id))!.Value;
        await f.Tracker.QueuedAsync("verification", id, attempt);
        Assert.Equal("queued", await f.Tracker.StatusAsync("verification", id));
        var message = new SendEmailMessage
        {
            To = "fixture@fixture.invalid",
            Body = "synthetic",
            DeliveryKind = "verification",
            DeliveryEntityId = id,
            DeliveryAttemptId = attempt
        };
        await f.Tracker.DeliverAsync(message, () => f.Mail.SendEmailAsync(message.To, "Fixture", message.Body));
        Assert.Equal("sent", await f.Tracker.StatusAsync("verification", id));
        await f.Tracker.DeliverAsync(message, () => throw new InvalidOperationException("Duplicate must not send"));
        await f.AllowRetryAsync("verification", id);
        var replacement = (await f.Tracker.BeginAsync("verification", id))!.Value;
        await f.Tracker.DeliverAsync(message, () => throw new InvalidOperationException("Stale attempt must not send"));
        Assert.Equal("pending", await f.Tracker.StatusAsync("verification", id));
        Assert.NotEqual(attempt, replacement);
        Assert.Single(f.Mail.Messages);
    }

    [Fact]
    public async Task Concurrent_delivery_claim_and_resend_rate_limits_are_persisted()
    {
        await using var f = await MailFixture.CreateAsync(_sql);
        var id = await f.CreatePendingUserAsync();
        var claims = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => f.Tracker.BeginAsync("verification", id)));
        Assert.Single(claims.Where(x => x.HasValue));
        for (var i = 0; i < 2; i++)
        {
            await f.AllowRetryAsync("verification", id);
            Assert.NotNull(await f.Tracker.BeginAsync("verification", id));
        }
        await f.AllowRetryAsync("verification", id);
        Assert.Null(await f.Tracker.BeginAsync("verification", id));
    }
}

internal sealed class MailFixture : IAsyncDisposable
{
    private readonly SqlServerIntegrationFixture _sql;
    private readonly List<string> _users = new();
    private int _smtp;
    private ServiceProvider _provider = null!;
    public FakeMail Mail { get; } = new();
    public SqlEmailDeliveryTracker Tracker { get; private set; } = null!;
    public DirectEmailDispatcher Dispatcher { get; private set; } = null!;
    public AuthService Auth { get; private set; } = null!;
    public IDistributedRateLimiter Limiter => _provider.GetRequiredService<IDistributedRateLimiter>();
    private MailFixture(SqlServerIntegrationFixture sql) => _sql = sql;

    public static async Task<MailFixture> CreateAsync(SqlServerIntegrationFixture sql)
    {
        var f = new MailFixture(sql);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = sql.ConnectionString,
                ["Deployment:Mode"] = "SaaS",
                ["Jwt:SecretKey"] = new string('x', 64),
                ["App:FrontendBaseUrl"] = "https://app.fixture.invalid"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddTaskRiteApplicationLayer();
        services.AddSingleton<IRateLimitCounterStore, SqlRateLimitCounterStore>();
        f._provider = services.BuildServiceProvider();
        f.Tracker = new SqlEmailDeliveryTracker(config);
        f.Dispatcher = new DirectEmailDispatcher(f.Mail, NullLogger<DirectEmailDispatcher>.Instance, f.Tracker);
        f.Auth = new AuthService(
            new AuthRepository(config),
            new AuthEmailSender(f.Dispatcher, config),
            f.Limiter,
            new JwtTokenService(config),
            new SaasFixtureEntitlement(),
            config,
            f.Tracker);
        await using var c = await sql.OpenConnectionAsync();
        f._smtp = await c.ExecuteScalarAsync<int>("""
            INSERT dbo.Smtp_Settings(Host,Port,Username,Password,Enable_Ssl,From_Email,From_Name)
            VALUES('fixture.invalid',2525,'synthetic','synthetic',0,'fixture@fixture.invalid','Fixture');
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """);
        return f;
    }

    public RegisterRequest Request()
    {
        var name = "mail_" + Guid.NewGuid().ToString("N")[..20];
        _users.Add(name);
        return new()
        {
            Username = name,
            Email = name + "@fixture.invalid",
            Password = "SyntheticPass123!",
            WorkspaceName = "Fixture workspace",
            Name = "Fixture",
            Surname = "User"
        };
    }

    public async Task<int> CreatePendingUserAsync()
    {
        var request = Request();
        var result = await Auth.RegisterAsync(request);
        Assert.True(result.Succeeded);
        await using var c = await _sql.OpenConnectionAsync();
        await c.ExecuteAsync(
            "DELETE dbo.EmailDeliveryAttempts WHERE Kind='verification' AND EntityId=@id",
            new { id = result.Value!.UserId });
        Mail.Messages.Clear();
        return result.Value.UserId;
    }

    public async Task AllowRetryAsync(string kind, int entity)
    {
        await using var c = await _sql.OpenConnectionAsync();
        await c.ExecuteAsync("""
            UPDATE dbo.EmailDeliveryAttempts
            SET LastRequestedAtUtc=DATEADD(minute,-2,SYSUTCDATETIME())
            WHERE Kind=@kind AND EntityId=@entity
            """, new { kind, entity });
    }

    public async ValueTask DisposeAsync()
    {
        await using var c = await _sql.OpenConnectionAsync();
        var users = (await c.QueryAsync<int>("SELECT ID FROM dbo.Users WHERE Username IN @names", new { names = _users })).ToArray();
        foreach (var id in users)
        {
            var accounts = (await c.QueryAsync<int>("SELECT Id FROM dbo.Accounts WHERE OwnerUserId=@id", new { id })).ToArray();
            await c.ExecuteAsync("""
                DELETE dbo.EmailDeliveryAttempts
                WHERE Kind='verification' AND EntityId=@id;
                DELETE dbo.Login_OTP_Tokens
                WHERE User_ID=@id;
                DELETE dbo.RefreshTokens
                WHERE UserId=@id;
                DELETE dbo.Principals
                WHERE User_ID=@id
                """, new { id });
            foreach (var account in accounts)
                await c.ExecuteAsync("""
                    DELETE pc
                    FROM dbo.ProductColumns pc
                    JOIN dbo.Products p ON p.ID=pc.ProductId
                    WHERE p.AccountId=@account;
                    DELETE pu
                    FROM dbo.Product_Users pu
                    JOIN dbo.Products p ON p.ID=pu.Product_ID
                    WHERE p.AccountId=@account;
                    DELETE dbo.Products
                    WHERE AccountId=@account;
                    DELETE dbo.Subscriptions
                    WHERE AccountId=@account;
                    DELETE dbo.AccountUsers
                    WHERE AccountId=@account;
                    DELETE dbo.Accounts
                    WHERE Id=@account
                    """, new { account });
            await c.ExecuteAsync("DELETE dbo.User_Profiles WHERE User_ID=@id; DELETE dbo.Users WHERE ID=@id", new { id });
        }
        await c.ExecuteAsync("DELETE dbo.Smtp_Settings WHERE ID=@id", new { id = _smtp });
        await _provider.DisposeAsync();
    }

    internal sealed class SaasFixtureEntitlement : IEntitlementService
    {
        public DeploymentMode Mode => DeploymentMode.SaaS;
        public bool IsEntitlementAvailable => true;
        public IReadOnlyCollection<string> GetFeatures() => Array.Empty<string>();
        public IReadOnlyDictionary<string, int?> GetLimits() => new Dictionary<string, int?>();
        public int? GetLimit(string key) => null;
        public bool HasFeature(string key) => false;
        public EntitlementCheckResult CheckFeature(string? key) => EntitlementCheckResult.Denied("fixture");
    }

    internal sealed class FakeMail : IEmailDeliveryService
    {
        public List<(string To, string Subject, string Body)> Messages { get; } = new();
        public string? Failure { get; set; }
        public Func<Task>? BeforeSend { get; set; }

        public async Task SendEmailAsync(
            string recipient,
            string subject,
            string body,
            bool isHtml = false,
            CancellationToken cancellationToken = default)
        {
            Messages.Add((recipient, subject, body));
            if (BeforeSend != null)
                await BeforeSend();
            // Explicit provider rejection/pre-send timeout. A raw transport timeout
            // has an UNKNOWN acceptance outcome and is a different scenario.
            if (Failure is "timeout" or "smtp")
                throw new MessageDeliveryException(DeliveryOutcome.TransientFailure);
            if (Failure == "unknown")
                throw new MessageDeliveryException(DeliveryOutcome.Unknown);
        }
    }
}
