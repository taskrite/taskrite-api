using System.Security.Claims;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Auth;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class SignInTests(TestDatabase test)
{
    private readonly IConfiguration _configuration = test.ConfigurationWith(
        ("Auth:LoginOtp:ActiveKeyId", "k1"), ("Auth:LoginOtp:Keys:k1", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));

    // One repository per request, as in the application: it remembers the codes claimed in that request.
    private AuthRepository Auth() => new(_configuration, rateLimiter: new UnlimitedRate());

    [Fact]
    public async Task Login_finds_the_user_in_any_case_and_a_password_changes_only_from_the_known_hash()
    {
        var name = TestData.Unique("Login");
        var userId = await test.Data.UserAsync(name);

        var user = await Auth().GetUserForLoginAsync(name.ToUpperInvariant());
        Assert.Equal((userId, name, "not-a-hash", true, true), (user!.UserId, user.Username, user.PasswordHash, user.IsActive, user.IsEmailVerified));
        Assert.Null(await Auth().GetUserForLoginAsync(name + "x"));
        Assert.True(await Auth().UsernameExistsAsync(name.ToLowerInvariant()));
        Assert.True(await Auth().EmailExistsAsync(name.ToUpperInvariant() + "@EXAMPLE.TEST"));
        Assert.False(await Auth().EmailExistsAsync(name));

        Assert.False(await Auth().UpdatePasswordHashAsync(userId, "NOT-A-HASH", "wrong"));
        var changed = await Concurrency.TogetherAsync(5, index => Auth().UpdatePasswordHashAsync(userId, "not-a-hash", "hash-" + index));
        Assert.Single(changed, true);
        Assert.Equal(("hash-" + Array.IndexOf(changed, true), true), await Auth().GetPasswordVerificationUserAsync(userId));
    }

    [Fact]
    public async Task Smtp_settings_are_the_newest_active_ones()
    {
        await test.Data.InsertAsync("""
            INSERT INTO dbo.Smtp_Settings (Host, Port, Username, Password, From_Email, From_Name)
            VALUES ('old', 25, 'u', 'p', 'a@example.test', 'n')
            """, key: "ID");
        await test.Data.InsertAsync("""
            INSERT INTO dbo.Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name)
            VALUES ('new', 26, 'u', 'p', 0, 'a@example.test', 'n')
            """, key: "ID");
        await test.Data.InsertAsync("""
            INSERT INTO dbo.Smtp_Settings (Host, Port, Username, Password, From_Email, From_Name, Is_Active)
            VALUES ('off', 27, 'u', 'p', 'a@example.test', 'n', 0)
            """, key: "ID");
        var settings = await Auth().GetActiveSmtpSettingsAsync();
        Assert.Equal(("new", 26, false), (settings!.Host, settings.Port, settings.EnableSsl));
    }

    [Fact]
    public async Task Registration_creates_account_and_workspace_and_a_name_or_address_only_once()
    {
        var name = TestData.Unique("reg");
        var first = await RegisterAsync(name, name + "@example.test", "Acme " + name, "acme-" + name);
        Assert.True(first is { UserId: > 0, AccountId: > 0, ProductId: > 0 });
        Assert.Equal(4, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ProductColumns WHERE ProductId=@ProductId", new { first.ProductId }));

        var second = await RegisterAsync(name + "b", name + "b@example.test", "Acme " + name, "acme-" + name);
        Assert.Equal("acme-" + name + "-2", await test.Data.ScalarAsync<string>("SELECT Slug FROM dbo.Accounts WHERE Id=@AccountId", new { second.AccountId }));

        // The same name in different case, then the same address with different names.
        Assert.Equal(1, await Concurrency.CountSuccessesAsync<InvalidOperationException>(5, index =>
            RegisterAsync(index % 2 == 0 ? name + "c" : name.ToUpperInvariant() + "C", $"{name}c{index}@example.test", "A", $"{name}-c{index}")));
        Assert.Equal(1, await Concurrency.CountSuccessesAsync<InvalidOperationException>(5, index =>
            RegisterAsync($"{name}d{index}", index % 2 == 0 ? name + "d@example.test" : name.ToUpperInvariant() + "D@EXAMPLE.TEST", "A", $"{name}-d{index}")));
    }

    [Fact]
    public async Task Verification_token_is_kept_while_valid_and_confirms_the_address_once()
    {
        var name = TestData.Unique("verify");
        var registered = await RegisterAsync(name, name + "@example.test", "Acme " + name, "acme-" + name);
        var known = await Auth().GetUserForVerificationAsync(name);
        Assert.Equal(
            (registered.UserId, false, true, "Acme " + name, "First " + name),
            (known!.UserId, known.IsEmailVerified, known.HasWorkspace, known.AccountName, known.WorkspaceName));

        await test.Data.ExecuteAsync("UPDATE dbo.Users SET EmailVerificationToken=NULL WHERE ID=@UserId", new { registered.UserId });
        var tokens = await Concurrency.TogetherAsync(5, index => Auth().EnsureEmailVerificationTokenAsync(registered.UserId, $"{name}-{index}", DateTime.UtcNow.AddDays(1)));
        var token = Assert.Single(tokens.Distinct());

        var claims = await Concurrency.TogetherAsync(6, _ => Auth().ClaimEmailVerificationTokenAsync(token));
        Assert.Equal(registered.UserId, Assert.Single(claims, claim => claim != null)!.UserId);
        Assert.True((await Auth().GetUserForVerificationAsync(name))!.IsEmailVerified);
        Assert.Null(await Auth().ClaimEmailVerificationTokenAsync(token));
    }

    [Fact]
    public async Task Login_code_is_accepted_once()
    {
        var userId = await test.Data.UserAsync();
        var challenge = TestData.Unique("otp");
        await Auth().CreateLoginOtpAsync(userId, "123456", challenge, TurkeyTime.Now.AddMinutes(5));

        Assert.Null(await Auth().ClaimLoginOtpAsync(challenge.ToUpperInvariant(), "123456"));
        var claims = await Concurrency.TogetherAsync(8, _ => Auth().ClaimLoginOtpAsync(challenge, "123456"));
        Assert.Equal(userId, Assert.Single(claims, claim => claim != null));
        Assert.Null(await Auth().ClaimLoginOtpAsync(challenge, "123456"));
        Assert.Equal(userId, (await Auth().GetOtpUserAsync(userId))!.UserId);
    }

    [Fact]
    public async Task Wrong_login_codes_are_all_counted_and_close_the_challenge()
    {
        var userId = await test.Data.UserAsync();
        var open = TestData.Unique("otp");
        await Auth().CreateLoginOtpAsync(userId, "123456", open, TurkeyTime.Now.AddMinutes(5));
        await Concurrency.TogetherAsync(4, _ => Auth().ClaimLoginOtpAsync(open, "000000"));
        Assert.Equal(4, await FailedAttemptsAsync(open));
        Assert.Equal(userId, await Auth().ClaimLoginOtpAsync(open, "123456"));

        var closed = TestData.Unique("otp");
        await Auth().CreateLoginOtpAsync(userId, "123456", closed, TurkeyTime.Now.AddMinutes(5));
        Assert.All(await Concurrency.TogetherAsync(10, _ => Auth().ClaimLoginOtpAsync(closed, "000000")), Assert.Null);
        Assert.Equal(5, await FailedAttemptsAsync(closed));
        Assert.Null(await Auth().ClaimLoginOtpAsync(closed, "123456"));
    }

    [Fact]
    public async Task New_login_codes_replace_each_other_so_one_stays_usable()
    {
        var userId = await test.Data.UserAsync();
        var challenges = Enumerable.Range(0, 5).Select(_ => TestData.Unique("otp")).ToArray();
        await Concurrency.TogetherAsync(5, async index =>
        {
            await Auth().CreateLoginOtpAsync(userId, "123456", challenges[index], TurkeyTime.Now.AddMinutes(5));
            return true;
        });
        var claims = await Concurrency.TogetherAsync(5, index => Auth().ClaimLoginOtpAsync(challenges[index], "123456"));
        Assert.Single(claims, claim => claim == userId);

        await Auth().CreateLoginOtpAsync(userId, "123456", challenges[0] + "x", TurkeyTime.Now.AddMinutes(5));
        await test.Data.ExecuteAsync("UPDATE dbo.Login_OTP_Tokens SET Expires_At=@past WHERE User_ID=@userId", new { userId, past = TurkeyTime.Now.AddSeconds(-1) });
        Assert.Null(await Auth().ClaimLoginOtpAsync(challenges[0] + "x", "123456"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Auth().CreateLoginOtpAsync(int.MaxValue, "123456", TestData.Unique("otp"), TurkeyTime.Now.AddMinutes(5)));
    }

    [Fact]
    public async Task Login_codes_wait_for_a_running_change_of_the_user()
    {
        var userId = await test.Data.UserAsync();
        var challenge = TestData.Unique("otp");
        await test.WaitsForAsync(Concurrency.UserRow(userId), async () =>
        {
            await Auth().CreateLoginOtpAsync(userId, "123456", challenge, TurkeyTime.Now.AddMinutes(5));
            return true;
        });
        Assert.Equal(userId, await test.WaitsForAsync(Concurrency.UserRow(userId), () => Auth().ClaimLoginOtpAsync(challenge, "123456")));
    }

    [Fact]
    public async Task Refresh_token_rotates_once_and_its_reuse_ends_the_session()
    {
        var userId = await test.Data.UserAsync();
        var token = NewToken();
        var session = await Auth().CreateRefreshTokenAsync(userId, token, TurkeyTime.Now.AddDays(1), "127.0.0.1");

        var rotations = await Concurrency.TogetherAsync(6, _ => RotateAsync(token, NewToken()));
        var winner = Assert.Single(rotations, rotation => rotation.Revoked).User!;
        Assert.Equal((userId, session), (winner.UserId, winner.AuthSessionId));
        // The other requests presented a used token, which revokes the whole family.
        Assert.Equal(0, await LiveTokensAsync(userId));
        Assert.Equal(2, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId=@userId", new { userId }));
    }

    [Fact]
    public async Task Refresh_token_can_be_rotated_again_and_revoked()
    {
        var userId = await test.Data.UserAsync();
        string first = NewToken(), second = NewToken(), other = NewToken();
        await Auth().CreateRefreshTokenAsync(userId, first, TurkeyTime.Now.AddDays(1), "127.0.0.1");
        await Auth().CreateRefreshTokenAsync(userId, other, TurkeyTime.Now.AddDays(1), "127.0.0.1");

        Assert.True((await test.WaitsForAsync(Concurrency.UserRow(userId), () => RotateAsync(first, second))).Revoked);
        Assert.Equal((null, false), await RotateAsync(NewToken(), NewToken()));
        Assert.Equal(2, await LiveTokensAsync(userId));

        Assert.False(await Auth().RevokeRefreshTokenAsync(second, userId + 1));
        var revoked = await test.WaitsForAsync(Concurrency.UserRow(userId), () => Concurrency.TogetherAsync(4, _ => Auth().RevokeRefreshTokenAsync(second, userId)));
        Assert.Single(revoked, true);
        Assert.Equal((null, false), await RotateAsync(second, NewToken()));
        Assert.Equal(1, await LiveTokensAsync(userId));
        Assert.True(await Auth().RevokeRefreshTokenAsync(other));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Auth().CreateRefreshTokenAsync(int.MaxValue, NewToken(), TurkeyTime.Now.AddDays(1), "127.0.0.1"));
    }

    [Fact]
    public async Task Revocation_and_rotation_at_the_same_time_leave_no_live_token()
    {
        var userId = await test.Data.UserAsync();
        for (var round = 0; round < 5; round++)
        {
            var token = NewToken();
            var session = await Auth().CreateRefreshTokenAsync(userId, token, TurkeyTime.Now.AddDays(1), "127.0.0.1");
            using var validator = new AuthSessionValidator(_configuration);
            await Concurrency.TogetherAsync(2, async index =>
            {
                if (index == 0)
                    await validator.RevokeAsync(Principal(userId, session));
                else
                    await RotateAsync(token, NewToken());
                return true;
            });
            Assert.Equal(0, await LiveTokensAsync(userId));
        }
    }

    [Fact]
    public async Task Sessions_are_listed_validated_and_revoked_for_their_own_user_only()
    {
        var userId = await test.Data.UserAsync();
        var stranger = await test.Data.UserAsync();
        var token = NewToken();
        var first = await Auth().CreateRefreshTokenAsync(userId, token, TurkeyTime.Now.AddDays(1), "10.0.0.1");
        var second = await Auth().CreateRefreshTokenAsync(userId, NewToken(), TurkeyTime.Now.AddDays(1), "10.0.0.2");
        Assert.True((await RotateAsync(token, NewToken(), "10.0.0.3")).Revoked);
        using var validator = new AuthSessionValidator(_configuration);
        var sessions = new AccountSecurityRepository(_configuration);

        var listed = await sessions.ListActiveSessionsAsync(userId);
        Assert.Equal(new[] { first, second }.Order(), listed.Select(session => session.Id).Order());
        Assert.Equal("10.0.0.3", listed.Single(session => session.Id == first).IpAddress);
        Assert.All(listed, session => Assert.True(session.ExpiresAt > TurkeyTime.Now.AddHours(23) && session.SignedInAt <= session.LastActiveAt));
        Assert.Empty(await sessions.ListActiveSessionsAsync(stranger));

        Assert.True(await validator.IsActiveAsync(Principal(userId, first)));
        Assert.False(await validator.IsActiveAsync(Principal(stranger, first)));
        Assert.Equal(0, await validator.RevokeUserSessionsAsync(stranger, [first]));
        Assert.Equal(1, await test.WaitsForAsync(Concurrency.UserRow(userId), () => validator.RevokeUserSessionsAsync(userId, [first, Guid.NewGuid()])));
        Assert.False(await validator.IsActiveAsync(Principal(userId, first)));
        Assert.Equal(second, Assert.Single(await sessions.ListActiveSessionsAsync(userId)).Id);

        // A new password ends the remaining session.
        Assert.True(await Auth().UpdatePasswordHashAsync(userId, "not-a-hash", "new-hash"));
        Assert.False(await validator.IsActiveAsync(Principal(userId, second)));
        Assert.Empty(await sessions.ListActiveSessionsAsync(userId));
    }

    [Fact]
    public async Task Administrator_session_is_active_until_it_is_revoked()
    {
        var (adminId, session) = await AdministratorAsync();
        using var validator = new AuthSessionValidator(_configuration);
        Assert.True(await validator.IsActiveAsync(Principal(adminId, session, "system_admin")));
        Assert.False(await validator.IsActiveAsync(Principal(adminId, Guid.NewGuid(), "system_admin")));
        await test.Data.ExecuteAsync("UPDATE dbo.System_Admin_RefreshTokens SET IsRevoked=1 WHERE AdminUserId=@adminId", new { adminId });
        Assert.False(await validator.IsActiveAsync(Principal(adminId, session, "system_admin")));
    }

    /// <summary>Needs Admin/SystemAdminAuthRepository.</summary>
    [Fact]
    public async Task Administrator_logout_revokes_the_session()
    {
        var (adminId, session) = await AdministratorAsync();
        using var validator = new AuthSessionValidator(_configuration);
        await validator.RevokeAsync(Principal(adminId, session, "system_admin"));
        Assert.False(await validator.IsActiveAsync(Principal(adminId, session, "system_admin")));
    }

    [Theory]
    [InlineData("ALTER TABLE dbo.Login_OTP_Tokens DROP CONSTRAINT CK_LoginOtp_NoPlaintext")]
    [InlineData("DROP INDEX {0}")]
    public async Task Login_codes_are_refused_when_the_table_does_not_protect_them(string damage)
    {
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await LoginOtpStorageSchema.RequireAsync(connection, transaction, default);
        await connection.ExecuteAsync(
            string.Format(damage, test.IsPostgreSql ? "dbo.UX_LoginOtp_OneActiveUser" : "UX_LoginOtp_OneActiveUser ON dbo.Login_OTP_Tokens"),
            transaction: transaction);
        await Assert.ThrowsAsync<InvalidOperationException>(() => LoginOtpStorageSchema.RequireAsync(connection, transaction, default));
    }

    [Fact]
    public async Task Protected_refresh_token_storage_is_refused_while_its_policy_is_missing()
    {
        var configuration = test.ConfigurationWith(
            ("Auth:RefreshTokens:Mode", "HmacV1"), ("Auth:RefreshTokens:ActiveKeyId", "k1"),
            ("Auth:RefreshTokens:Keys:k1", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        var policy = new RefreshTokenFingerprintPolicy(configuration);
        await using var connection = await test.OpenAsync();
        var failure = await Record.ExceptionAsync(() => RefreshTokenStorageSchema.RequireAsync(connection, null, policy, false, default));
        Assert.NotNull(failure);
    }

    private Task<RegisterResponse> RegisterAsync(string username, string email, string account, string slug)
        => Auth().RegisterSelfServeAccountAsync(
            new RegisterRequest { Username = username, Email = email, Name = "Grace", Surname = "Hopper", AccountName = account, WorkspaceName = "First " + username },
            "hash", slug, TestData.Unique("token"), DateTime.UtcNow.AddDays(1));

    private Task<(AuthRefreshUserRecord? User, bool Revoked)> RotateAsync(string token, string next, string ip = "127.0.0.1")
        => Auth().RotateRefreshTokenAsync(token, next, TurkeyTime.Now.AddDays(1), ip);

    private string NewToken() => new RefreshTokenFingerprintPolicy(_configuration).ForWrite(Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)));

    private Task<int> LiveTokensAsync(int userId)
        => test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId=@userId AND IsRevoked=0", new { userId });

    private Task<int> FailedAttemptsAsync(string challenge)
        => test.Data.ScalarAsync<int>("SELECT FailedAttempts FROM dbo.Login_OTP_Tokens WHERE Temp_Token=@challenge", new { challenge });

    private async Task<(int AdminId, Guid Session)> AdministratorAsync()
    {
        var name = TestData.Unique("admin");
        var session = Guid.NewGuid();
        var adminId = await test.Data.InsertAsync("""
            INSERT INTO dbo.System_Admin_Users (Username, Email, DisplayName, PasswordHash)
            VALUES (@name, @name, @name, 'hash')
            """, new { name });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.System_Admin_RefreshTokens (AdminUserId, TokenHash, ExpiresAtUtc)
            VALUES (@adminId, @hash, @expiry)
            """,
            new { adminId, hash = session.ToString("N") + Guid.NewGuid().ToString("N"), expiry = DateTime.UtcNow.AddDays(1) });
        return (adminId, session);
    }

    private static ClaimsPrincipal Principal(int userId, Guid session, string role = "user") => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()), new Claim("sid", session.ToString()), new Claim(ClaimTypes.Role, role),
        new Claim("exp", DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds().ToString())
    ], "test"));

    private sealed class UnlimitedRate : IDistributedRateLimiter
    {
        public Task<RateLimitDecision> CheckAsync(
            string policyName,
            IEnumerable<RateLimitDimension> dimensions,
            int permitLimit,
            TimeSpan window,
            CancellationToken cancellationToken = default)
            => Task.FromResult(RateLimitDecision.Allowed(policyName, ""));

        public Task<RateLimitDecision> ConsumeAsync(
            string policyName,
            IEnumerable<RateLimitDimension> dimensions,
            int permitLimit,
            TimeSpan window,
            CancellationToken cancellationToken = default)
            => Task.FromResult(RateLimitDecision.Allowed(policyName, ""));

        public Task ClearAsync(string policyName, IEnumerable<RateLimitDimension> dimensions, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
