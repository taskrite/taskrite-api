using System.Reflection;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Security.RateLimiting;
using TaskRite.DatabaseMigrator;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Only the existing signed native runner may create this fresh child catalog.
// Every opened test connection revalidates actual SQL host/catalog/run/nonce.
public sealed class LoginOtpVerifierIntegrationTests(OtpVerifierSqlFixture db) : IClassFixture<OtpVerifierSqlFixture>
{
    private static string Token() => Guid.NewGuid().ToString("N");
    private static string Code() => LoginOtpProtection.GenerateCode();
    private static string Wrong(string code) => (code[0] == '0' ? "1" : "0") + code[1..];

    [Fact]
    public async Task New_storage_is_verifier_only_correct_code_consumes_once_and_replay_is_denied()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        var repo = db.Repository();
        await repo.CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        await using var c = await db.Open();
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE Code IS NOT NULL"));
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.Login_OTP_Tokens
            WHERE User_ID=@user AND DATALENGTH(CodeVerifier)=32 AND VerifierKeyId='ephemeral-a'
            AND Purpose='login'
            """, new { user }));
        Assert.True((await repo.ClaimLoginOtpAsync(token, code)) == user);
        Assert.Null(await repo.ClaimLoginOtpAsync(token, code));
    }

    [Fact]
    public async Task Parallel_correct_verifications_have_exactly_one_SQL_consumer()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        await db.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Enumerable.Range(0, 12).Select(async _ =>
        {
            await start.Task;
            return await db.Repository().ClaimLoginOtpAsync(token, code);
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(pending);
        Assert.Equal(1, results.Count(value => value == user));
        await using var c = await db.Open();
        Assert.True(await c.ExecuteScalarAsync<bool>("SELECT Is_Used FROM dbo.Login_OTP_Tokens WHERE Temp_Token=@token", new { token }));
    }

    [Fact]
    public async Task Parallel_service_verifications_create_exactly_one_real_refresh_session()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        await db.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Enumerable.Range(0, 8).Select(async i =>
        {
            await start.Task;
            return await db.Service().VerifyLoginOtpAsync(new() { TempToken = token, Code = code }, "synthetic-" + Token() + i);
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(pending);
        Assert.Equal(1, results.Count(value => value.Succeeded));
        await using var c = await db.Open();
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId=@user", new { user }));
    }

    [Fact]
    public async Task Parallel_wrong_codes_stop_at_persisted_attempt_limit_and_correct_code_then_fails()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        await db.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => db.Repository().ClaimLoginOtpAsync(token, Wrong(code))));
        Assert.All(results, value => Assert.Null(value));
        await using var c = await db.Open();
        Assert.Equal(
            5,
            await c.ExecuteScalarAsync<int>("SELECT FailedAttempts FROM dbo.Login_OTP_Tokens WHERE Temp_Token=@token", new { token }));
        Assert.True(await c.ExecuteScalarAsync<bool>("SELECT Is_Used FROM dbo.Login_OTP_Tokens WHERE Temp_Token=@token", new { token }));
        Assert.Null(await db.Repository().ClaimLoginOtpAsync(token, code));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task Expired_or_exact_boundary_code_is_rejected_by_database_clock(int offsetSeconds)
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        var repo = db.Repository();
        await repo.CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        await using var c = await db.Open();
        await c.ExecuteAsync("""
            UPDATE dbo.Login_OTP_Tokens
            SET Expires_At=DATEADD(second,@offsetSeconds,
                DATETRUNC(second,CONVERT(datetime2,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'Turkey Standard Time')))
            WHERE Temp_Token=@token
            """, new { token, offsetSeconds });
        Assert.Null(await repo.ClaimLoginOtpAsync(token, code));
    }

    [Fact]
    public async Task Sequential_resend_invalidates_old_challenge_and_parallel_resends_leave_one_active()
    {
        var user = await db.User();
        var old = Token();
        var oldCode = Code();
        var repo = db.Repository();
        await repo.CreateLoginOtpAsync(user, oldCode, old, TurkeyTime.Now.AddMinutes(5));
        var challenges = Enumerable.Range(0, 6).Select(_ => (Token: Token(), Code: Code())).ToArray();
        await Task.WhenAll(challenges.Select(pair => db.Repository().CreateLoginOtpAsync(
            user,
            pair.Code,
            pair.Token,
            TurkeyTime.Now.AddMinutes(5))));
        Assert.Null(await repo.ClaimLoginOtpAsync(old, oldCode));
        await using var c = await db.Open();
        Assert.Equal(
            1,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE User_ID=@user AND Is_Used=0", new { user }));
        var accepted = await Task.WhenAll(challenges.Select(pair => db.Repository().ClaimLoginOtpAsync(pair.Token, pair.Code)));
        Assert.Equal(1, accepted.Count(value => value == user));
    }

    [Fact]
    public async Task Resend_verify_race_serializes_without_replaying_old_challenge_or_losing_new_one()
    {
        for (var iteration = 0; iteration < 6; iteration++)
        {
            var user = await db.User();
            var old = Token();
            var next = Token();
            var oldCode = Code();
            var newCode = Code();
            await db.Repository().CreateLoginOtpAsync(user, oldCode, old, TurkeyTime.Now.AddMinutes(5));
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var verify = Task.Run(async () =>
            {
                await start.Task;
                return await db.Repository().ClaimLoginOtpAsync(old, oldCode);
            });
            var resend = Task.Run(async () =>
            {
                await start.Task;
                await db.Repository().CreateLoginOtpAsync(user, newCode, next, TurkeyTime.Now.AddMinutes(5));
            });
            start.SetResult();
            await Task.WhenAll(verify, resend);
            // Either serial order is valid. Once resend committed the old token can never win again.
            var verifiedUser = await verify;
            Assert.True(verifiedUser == null || verifiedUser == user);
            Assert.Null(await db.Repository().ClaimLoginOtpAsync(old, oldCode));
            Assert.True((await db.Repository().ClaimLoginOtpAsync(next, newCode)) == user);
            Assert.Null(await db.Repository().ClaimLoginOtpAsync(next, newCode));
        }
    }

    [Fact]
    public async Task User_binding_and_purpose_constraint_prevent_cross_context_use()
    {
        var user = await db.User();
        var other = await db.User();
        var token = Token();
        var code = Code();
        await db.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        await using var c = await db.Open();
        await c.ExecuteAsync("UPDATE dbo.Login_OTP_Tokens SET User_ID=@other WHERE Temp_Token=@token", new { other, token });
        Assert.Null(await db.Repository().ClaimLoginOtpAsync(token, code));
        await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync(
            "UPDATE dbo.Login_OTP_Tokens SET Purpose='reset' WHERE Temp_Token=@token",
            new { token }));
    }

    [Fact]
    public async Task Key_rotation_verifies_retained_key_and_missing_wrong_or_removed_keys_fail_closed()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        await db.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        var missing = db.Configuration(d => d.Remove("Auth:LoginOtp:Keys:ephemeral-a"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Repository(missing).ClaimLoginOtpAsync(token, code));
        var wrong = db.Configuration(d => d["Auth:LoginOtp:Keys:ephemeral-a"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.Null(await db.Repository(wrong).ClaimLoginOtpAsync(token, code));
        var next = db.Configuration(d =>
        {
            d["Auth:LoginOtp:ActiveKeyId"] = "ephemeral-b";
            d["Auth:LoginOtp:Keys:ephemeral-b"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        });
        Assert.True((await db.Repository(next).ClaimLoginOtpAsync(token, code)) == user);
        var second = Token();
        await db.Repository().CreateLoginOtpAsync(user, code, second, TurkeyTime.Now.AddMinutes(5));
        var removed = db.Configuration(d =>
        {
            d.Remove("Auth:LoginOtp:Keys:ephemeral-a");
            d["Auth:LoginOtp:ActiveKeyId"] = "ephemeral-b";
            d["Auth:LoginOtp:Keys:ephemeral-b"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        });
        Assert.Null(await db.Repository(removed).ClaimLoginOtpAsync(second, code));
    }

    [Fact]
    public async Task Database_constraint_rejects_old_plaintext_writers()
    {
        var user = await db.User();
        await using var c = await db.Open();
        await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync("""
            INSERT dbo.Login_OTP_Tokens(User_ID,Code,Temp_Token,Expires_At)
            VALUES(@user,N'LEGACY',@token,SYSDATETIME())
            """, new { user, token = Token() }));
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE Code IS NOT NULL"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migration_clears_legacy_rows_and_legacy_schema_is_never_used_as_fallback(bool legacyVarchar)
    {
        await using var legacy = new OtpVerifierSqlFixture(legacyVarchar, applyMigration: false);
        await legacy.InitializeAsync();
        var user = await legacy.User();
        await using var c = await legacy.Open();
        await c.ExecuteAsync("""
            INSERT dbo.Login_OTP_Tokens(User_ID,Code,Temp_Token,Expires_At)
            VALUES(@user,N'LEGACY',N'legacy-challenge',DATEADD(minute,5,SYSDATETIME()))
            """, new { user });
        await Assert.ThrowsAsync<InvalidOperationException>(() => legacy.Repository().CreateLoginOtpAsync(
            user,
            Code(),
            Token(),
            TurkeyTime.Now.AddMinutes(5)));
        await legacy.Migrate(c);
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE Code IS NOT NULL OR Is_Used=0"));
        Assert.Null(await legacy.Repository().ClaimLoginOtpAsync("legacy-challenge", "000007"));
        var token = Token();
        var code = Code();
        await legacy.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        await legacy.Migrate(c); // A second run leaves the issued challenge usable.
        Assert.True((await legacy.Repository().ClaimLoginOtpAsync(token, code)) == user);
    }

    [Fact]
    public async Task Session_insert_failure_consumes_OTP_and_retry_cannot_create_a_session()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        await db.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        await using (var setup = await db.Open())
            await setup.ExecuteAsync(
                $"ALTER TABLE dbo.RefreshTokens WITH CHECK ADD CONSTRAINT CK_OtpSessionFailure_{user} CHECK(UserId<>{user});");
        await Assert.ThrowsAsync<SqlException>(() => db.Service().VerifyLoginOtpAsync(
            new() { TempToken = token, Code = code },
            "synthetic-" + Token()));
        Assert.Null(await db.Repository().ClaimLoginOtpAsync(token, code));
        await using var c = await db.Open();
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId=@user", new { user }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mail_delivery_success_or_failure_never_persists_code_and_replacement_has_consistent_state(bool failDelivery)
    {
        var user = await db.User();
        var old = Token();
        var oldCode = Code();
        await db.Repository().CreateLoginOtpAsync(user, oldCode, old, TurkeyTime.Now.AddMinutes(5));
        await using var c = await db.Open();
        var username = await c.ExecuteScalarAsync<string>("SELECT Username FROM dbo.Users WHERE ID=@user", new { user })
            ?? throw new InvalidOperationException("Synthetic user missing.");
        string? delivered = null;
        var sender = OtpSqlProxy.Make<IAuthEmailSender>((method, args) =>
        {
            if (method != "SendLoginOtpAsync")
                throw new InvalidOperationException("Unexpected email method.");
            delivered = (string)args[3]!;
            return failDelivery ? Task.FromException(new IOException("Synthetic provider rejection.")) : Task.CompletedTask;
        });
        var log = new OtpTestLogger();
        var service = db.Service(sender, log);
        var issued = await service.LoginAsync(
            new() { Username = username, Password = OtpVerifierSqlFixture.Password },
            "synthetic-" + Token());
        Assert.NotNull(delivered);
        Assert.True(log.Messages.All(message => !message.Contains(delivered!, StringComparison.Ordinal)));
        Assert.Equal(!failDelivery, issued.Succeeded);
        Assert.Null(await db.Repository().ClaimLoginOtpAsync(old, oldCode));
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE Code IS NOT NULL"));
        Assert.Equal(
            1,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE User_ID=@user AND Is_Used=0", new { user }));
        if (failDelivery)
        {
            Assert.Null(issued.Value);
            return;
        }
        var verified = await service.VerifyLoginOtpAsync(
            new() { TempToken = issued.Value!.TempToken, Code = delivered! },
            "synthetic-" + Token());
        Assert.True(verified.Succeeded);
        Assert.False(
            (await service.VerifyLoginOtpAsync(
                new() { TempToken = issued.Value.TempToken, Code = delivered! },
                "synthetic-" + Token())).Succeeded);
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId=@user", new { user }));
    }

    [Fact]
    public async Task Distributed_user_budget_survives_new_challenges_and_repository_instances()
    {
        var user = await db.User();
        for (var i = 0; i < 3; i++)
        {
            var token = Token();
            var code = Code();
            await db.Repository().CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
            for (var attempt = 0; attempt < 5; attempt++)
                Assert.Null(await db.Repository().ClaimLoginOtpAsync(token, Wrong(code)));
        }
        var next = Token();
        var correct = Code();
        await db.Repository().CreateLoginOtpAsync(user, correct, next, TurkeyTime.Now.AddMinutes(5));
        Assert.Null(await db.Repository().ClaimLoginOtpAsync(next, correct));
        await using var c = await db.Open();
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>("SELECT FailedAttempts FROM dbo.Login_OTP_Tokens WHERE Temp_Token=@next", new { next }));
    }

    [Fact]
    public async Task Security_change_after_issuance_invalidates_challenge_even_without_trigger_help()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        var repo = db.Repository();
        await repo.CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        await using var c = await db.Open();
        await c.ExecuteAsync("UPDATE dbo.Users SET AuthSecurityVersion=AuthSecurityVersion+1 WHERE ID=@user", new { user });
        Assert.Null(await repo.ClaimLoginOtpAsync(token, code));
    }

    [Fact]
    public async Task Security_change_between_consume_and_session_insert_cannot_mint_a_fresh_version_session()
    {
        var user = await db.User();
        var token = Token();
        var code = Code();
        var repo = db.Repository();
        await repo.CreateLoginOtpAsync(user, code, token, TurkeyTime.Now.AddMinutes(5));
        Assert.True((await repo.ClaimLoginOtpAsync(token, code)) == user);
        Assert.NotNull(await repo.GetOtpUserAsync(user));
        await using var c = await db.Open();
        await c.ExecuteAsync("UPDATE dbo.Users SET AuthSecurityVersion=AuthSecurityVersion+1 WHERE ID=@user", new { user });
        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        var stored = new RefreshTokenFingerprintPolicy(db.Configuration()).ForWrite(raw);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.CreateRefreshTokenAsync(
            user,
            stored,
            TurkeyTime.Now.AddDays(7),
            "synthetic-ip"));
        Assert.Null(await repo.GetOtpUserAsync(user));
        Assert.Null(await repo.ClaimLoginOtpAsync(token, code));
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId=@user", new { user }));
    }
}

public sealed class OtpVerifierSqlFixture : IAsyncLifetime, IAsyncDisposable
{
    private SqlConnectionStringBuilder? target;
    private bool created;
    private readonly bool varchar;
    private readonly bool migrate;

    private readonly Dictionary<string, string?> secrets = new()
    {
        ["Auth:LoginOtp:ActiveKeyId"] = "ephemeral-a",
        ["Auth:LoginOtp:Keys:ephemeral-a"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
    };

    public const string Password = "Synthetic-only-password-OTP!";
    private static readonly string PasswordHash = PasswordHasher.HashPassword(Password);
    public OtpVerifierSqlFixture() : this(false, true) { }

    internal OtpVerifierSqlFixture(bool legacyVarchar, bool applyMigration)
    {
        varchar = legacyVarchar;
        migrate = applyMigration;
    }

    public async Task InitializeAsync()
    {
        TestIsolationContract.RequireNativeSandbox();
        target = DockerTestEnvironment.NewDatabaseTarget("OtpVerifier");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        created = true;
        await using var c = await Open();
        await c.ExecuteAsync("""
            CREATE TABLE dbo.Users(ID int IDENTITY PRIMARY KEY,Username nvarchar(128) NOT NULL,Password nvarchar(512) NOT NULL,
                Name nvarchar(128) NOT NULL DEFAULT('Synthetic'),Mail nvarchar(256) NOT NULL,Role_ID int NOT NULL DEFAULT(2),
                Is_Delete bit NOT NULL DEFAULT(0),Is_Active bit NOT NULL DEFAULT(1),IsEmailVerified bit NOT NULL DEFAULT(1),
                    AuthSecurityVersion bigint NOT NULL DEFAULT(2147484000));
            CREATE TABLE dbo.User_Profiles(User_ID int PRIMARY KEY,Name nvarchar(128) NULL);
            CREATE TABLE dbo.RefreshTokens(Id bigint IDENTITY PRIMARY KEY,UserId int NOT NULL,Token nvarchar(512) NOT NULL,
                ExpiresAt datetime2 NOT NULL,
                CreatedByIp nvarchar(64) NULL,AuthSessionId uniqueidentifier NOT NULL,AuthSecurityVersion bigint NOT NULL,
                    IsRevoked bit NOT NULL DEFAULT(0));
            CREATE TABLE dbo.Distributed_Rate_Limit_Counters(KeyHash varchar(64) PRIMARY KEY,CounterValue int NOT NULL,
                WindowStartedAtUtc datetime2 NOT NULL,ExpiresAtUtc datetime2 NOT NULL,UpdatedAtUtc datetime2 NOT NULL);
            """);
        // Two source-reviewed legacy shapes only, never a customer schema or backup.
        var codeType = varchar ? "varchar(6)" : "nvarchar(32)";
        await c.ExecuteAsync($"""
            CREATE TABLE dbo.Login_OTP_Tokens(ID bigint IDENTITY PRIMARY KEY,User_ID int NOT NULL,Code {codeType} NOT NULL,
                Temp_Token nvarchar(256) NOT NULL,Expires_At datetime2(0) NOT NULL,Is_Used bit NOT NULL DEFAULT(0),
                Created_At datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()));
            CREATE INDEX IX_Login_OTP_Tokens_User_Active ON dbo.Login_OTP_Tokens(User_ID,Is_Used,Expires_At) INCLUDE(Temp_Token,
                Code);
            """);
        if (migrate)
            await Migrate(c);
    }

    public async Task Migrate(SqlConnection c)
    {
        await DockerTestEnvironment.VerifyActualAsync(c);
        using var stream = typeof(OtpVerifierSqlFixture).Assembly.GetManifestResourceStream("LoginOtpVerifier.sql")
            ?? throw new InvalidOperationException("Migration resource unavailable.");
        var script = await new StreamReader(stream).ReadToEndAsync();
        await using var transaction = await c.BeginTransactionAsync();
        foreach (var batch in MigrationRunner.SplitBatches(script))
            await c.ExecuteAsync(batch, transaction: transaction, commandTimeout: 120);
        await transaction.CommitAsync();
    }

    public async Task<SqlConnection> Open()
    {
        TestIsolationContract.RequireNativeSandbox();
        DockerTestEnvironment.Validate(target!.ConnectionString);
        var c = new SqlConnection(target.ConnectionString);
        await c.OpenAsync();
        await DockerTestEnvironment.VerifyActualAsync(c);
        return c;
    }

    public IConfiguration Configuration(Action<Dictionary<string, string?>>? edit = null)
    {
        var d = new Dictionary<string, string?>(secrets) { ["ConnectionStrings:Default"] = target!.ConnectionString };
        edit?.Invoke(d);
        return new ConfigurationBuilder().AddInMemoryCollection(d).Build();
    }

    public IDistributedRateLimiter Limiter(IConfiguration? config = null)
        => new DistributedRateLimiter(
            new SqlRateLimitCounterStore(config ?? Configuration()),
            new SystemRateLimitClock(),
            new Monitor(),
            NullLogger<DistributedRateLimiter>.Instance);

    public AuthRepository Repository(IConfiguration? config = null) => new(config ?? Configuration(), rateLimiter: Limiter(config));

    public AuthService Service(IAuthEmailSender? sender = null, ILogger<AuthService>? logger = null)
        => new(
        Repository(),
        sender ?? OtpSqlProxy.Make<IAuthEmailSender>((_, _) => throw new InvalidOperationException("No real mail allowed.")),
        Limiter(),
        OtpSqlProxy.Make<IAuthTokenService>((method, _) => method == "GenerateRefreshToken"
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            : "synthetic-access"),
        OtpSqlProxy.Make<IEntitlementService>((_, _) => throw new InvalidOperationException("No external entitlements allowed.")),
        Configuration(),
        logger: logger,
        emailProvider: OtpSqlProxy.Make<IEmailProviderPolicy>((method, _) => method == "get_RequiresSmtpSettings"
            ? false
            : SystemEmailProvider.MicrosoftGraph));

    public async Task<int> User()
    {
        await using var c = await Open();
        var name = "otp_" + Guid.NewGuid().ToString("N");
        return await c.ExecuteScalarAsync<int>(
            "INSERT dbo.Users(Username,Password,Mail) OUTPUT INSERTED.ID VALUES(@name,@hash,@mail)",
            new { name, hash = PasswordHash, mail = name + "@fixture.invalid" });
    }

    public async Task DisposeAsync()
    {
        if (created)
        {
            await DockerTestEnvironment.DropDatabaseAsync(target!);
            created = false;
        }
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    private sealed class Monitor : IOptionsMonitor<DistributedRateLimitOptions>
    {
        public DistributedRateLimitOptions CurrentValue { get; } = new();
        public DistributedRateLimitOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<DistributedRateLimitOptions, string?> listener) => null;
    }
}

public sealed class OtpTestLogger : ILogger<AuthService>
{
    public List<string> Messages { get; } = [];
    public bool IsEnabled(LogLevel level) => true;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Messages.Add(formatter(state, exception));
}

public class OtpSqlProxy : DispatchProxy
{
    private Func<string, object?[], object?> invoke = null!;

    public static T Make<T>(Func<string, object?[], object?> callback) where T : class
    {
        var result = Create<T, OtpSqlProxy>();
        ((OtpSqlProxy)(object)result).invoke = callback;
        return result;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => invoke(method!.Name, args ?? []);
}
