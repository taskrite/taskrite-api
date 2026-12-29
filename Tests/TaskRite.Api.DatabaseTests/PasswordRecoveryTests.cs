using System.Security.Cryptography;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.ForgotPassword;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class PasswordRecoveryTests(TestDatabase test)
{
    private const string Code = "123456";

    private readonly ForgotPasswordRepository _recovery = new(test.ConfigurationWith(
        ("Auth:RecoverySecrets:ActiveKeyId", "k1"), ("Auth:RecoverySecrets:Keys:k1", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))));

    [Fact]
    public async Task Code_and_reset_token_work_once()
    {
        var (userId, mail) = await UserAsync();
        await CreateCodeAsync(userId, mail);

        Assert.Null(await VerifyAsync(mail, "000000", "never"));
        var verified = await Concurrency.TogetherAsync(6, index => VerifyAsync(index % 2 == 0 ? mail : mail.ToUpperInvariant(), Code, "Reset-" + index));
        Assert.Equal(userId, Assert.Single(verified, result => result != null));
        var token = "Reset-" + Array.FindIndex(verified, result => result != null);

        // Tokens are compared exactly, addresses are not.
        Assert.NotNull(await _recovery.CompletePasswordResetAsync(mail, token.ToUpperInvariant(), "hash-x"));
        var completed = await Concurrency.TogetherAsync(6, index => _recovery.CompletePasswordResetAsync(mail.ToUpperInvariant(), token, "hash-" + index));
        Assert.Single(completed, error => error == null);
        Assert.Equal("hash-" + Array.IndexOf(completed, null), await test.Data.ScalarAsync<string>("SELECT Password FROM dbo.Users WHERE ID=@userId", new { userId }));
        Assert.NotNull(await _recovery.CompletePasswordResetAsync(mail, token, "again"));
    }

    [Fact]
    public async Task Reset_ends_every_session()
    {
        var (userId, mail) = await UserAsync();
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.RefreshTokens (UserId, Token, ExpiresAt, AuthSessionId)
            VALUES (@userId, @token, @expiry, @session)
            """,
            new { userId, token = TestData.Unique("t"), expiry = TurkeyTime.Now.AddDays(1), session = Guid.NewGuid() });
        await CreateCodeAsync(userId, mail);
        Assert.Equal(userId, await VerifyAsync(mail, Code, "reset"));
        Assert.Null(await _recovery.CompletePasswordResetAsync(mail, "reset", "new-hash"));
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE UserId=@userId AND IsRevoked=0", new { userId }));
    }

    [Fact]
    public async Task Only_the_newest_code_is_open_and_only_until_it_expires()
    {
        var (userId, mail) = await UserAsync();
        await Concurrency.TogetherAsync(5, async index =>
        {
            await _recovery.CreateCodeAsync(userId, mail, "10000" + index, TurkeyTime.Now.AddMinutes(5));
            return true;
        });
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Password_Reset_Tokens WHERE User_ID=@userId AND Is_Reset_Used=0", new { userId }));
        var verified = await Concurrency.TogetherAsync(5, index => VerifyAsync(mail, "10000" + index, "reset-" + index));
        Assert.Single(verified, userId);

        await CreateCodeAsync(userId, mail);
        await test.Data.ExecuteAsync("UPDATE dbo.Password_Reset_Tokens SET Expires_At=@past WHERE User_ID=@userId", new { userId, past = TurkeyTime.Now.AddSeconds(-1) });
        Assert.Null(await VerifyAsync(mail, Code, "late"));
    }

    [Fact]
    public async Task Recovery_waits_for_a_running_change_of_the_user()
    {
        var (userId, mail) = await UserAsync();
        await test.WaitsForAsync(Concurrency.UserRow(userId), async () =>
        {
            await CreateCodeAsync(userId, mail);
            return true;
        });
        Assert.Equal(userId, await test.WaitsForAsync(Concurrency.UserRow(userId), () => VerifyAsync(mail, Code, "reset")));
        Assert.Null(await test.WaitsForAsync(Concurrency.UserRow(userId), () => _recovery.CompletePasswordResetAsync(mail, "reset", "new-hash")));
    }

    [Fact]
    public async Task Address_finds_the_active_account()
    {
        var (userId, mail) = await UserAsync();
        var user = await _recovery.GetUserByEmailAsync(mail);
        Assert.Equal((userId, "Ada Lovelace"), (user!.UserId, user.Name));
        await test.Data.ExecuteAsync("UPDATE dbo.User_Profiles SET Surname=NULL WHERE User_ID=@userId", new { userId });
        Assert.Equal("", (await _recovery.GetUserByEmailAsync(mail))!.Name);

        await test.Data.ExecuteAsync("UPDATE dbo.Users SET Is_Active=0 WHERE ID=@userId", new { userId });
        Assert.Null(await _recovery.GetUserByEmailAsync(mail));
        Assert.Null(await VerifyAsync(mail, Code, "reset"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateCodeAsync(userId, mail));
    }

    [Fact]
    public async Task Smtp_settings_are_the_newest_active_ones()
    {
        await test.Data.InsertAsync("""
            INSERT INTO dbo.Smtp_Settings (Host, Port, Username, Password, From_Email, From_Name)
            VALUES ('recovery', 2525, 'u', 'p', 'a@example.test', 'n')
            """, key: "ID");
        var settings = await _recovery.GetActiveSmtpSettingsAsync();
        Assert.Equal(("recovery", 2525, true), (settings!.Host, settings.Port, settings.EnableSsl));
    }

    private async Task<(int UserId, string Mail)> UserAsync()
    {
        var name = TestData.Unique("recover");
        return (await test.Data.UserAsync(name), name + "@example.test");
    }

    private Task CreateCodeAsync(int userId, string mail) => _recovery.CreateCodeAsync(userId, mail, Code, TurkeyTime.Now.AddMinutes(5));

    private Task<int?> VerifyAsync(string mail, string code, string resetToken) => _recovery.VerifyCodeAsync(mail, code, resetToken, TurkeyTime.Now.AddMinutes(5));
}
