using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.ForgotPassword;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class AccountRecoverySqlTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    internal static IConfiguration Config(IConfiguration source, string active = "synthetic", bool old = true, bool legacy = false)
        => new ConfigurationBuilder().AddConfiguration(source).AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:RecoverySecrets:ActiveKeyId"] = active,
            ["Auth:RecoverySecrets:Keys:synthetic"] = old
            ? Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("Synthetic recovery key 1, never production")))
            : null,
            ["Auth:RecoverySecrets:Keys:next"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
            "Synthetic recovery key 2, never production"))),
            ["Auth:RecoverySecrets:AllowLegacyPlaintext"] = legacy.ToString(),
            ["Auth:RecoverySecrets:LegacyReadUntilUtc"] = DateTimeOffset.UtcNow.AddMinutes(15).ToString("O")
        }).Build();

    [Fact]
    public async Task Secrets_never_reach_SQL_and_dump_fingerprints_cannot_be_used_as_credentials()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = d.MemberAUserId });
        var config = Config(sql.Configuration);
        var repo = new ForgotPasswordRepository(config);
        var token = "synthetic-reset-" + Guid.NewGuid().ToString("N");
        try
        {
            await repo.CreateCodeAsync(d.MemberAUserId, email!, "813429", TurkeyTime.Now.AddMinutes(5));
            var codeHash = await c.ExecuteScalarAsync<string>("""
                SELECT CodeFingerprint
                FROM dbo.Password_Reset_Tokens
                WHERE User_ID=@id AND Is_Code_Used=0
                """, new { id = d.MemberAUserId });
            Assert.StartsWith("rcf:v1:synthetic:", codeHash);
            Assert.DoesNotContain("813429", codeHash!);
            Assert.Null(await repo.VerifyCodeAsync(email!, "000000", token, TurkeyTime.Now.AddMinutes(15)));
            Assert.Equal(d.MemberAUserId, await repo.VerifyCodeAsync(email!, "813429", token, TurkeyTime.Now.AddMinutes(15)));
            var raw = await c.QuerySingleAsync("""
                SELECT Code,Reset_Token,CodeFingerprint,ResetTokenFingerprint
                FROM dbo.Password_Reset_Tokens
                WHERE User_ID=@id
                """, new { id = d.MemberAUserId });
            Assert.Equal("", (string)raw.Code);
            Assert.Null((string?)raw.Reset_Token);
            Assert.DoesNotContain(token, (string)raw.ResetTokenFingerprint);
            Assert.NotNull(await repo.CompletePasswordResetAsync(email!, (string)raw.ResetTokenFingerprint, "must-not-apply"));
            Assert.NotNull(await repo.CompletePasswordResetAsync(email!, "813429", "must-not-apply"));
            Assert.Null(await repo.CompletePasswordResetAsync(email!, token, "synthetic-password-hash"));
            Assert.NotNull(await repo.CompletePasswordResetAsync(email!, token, "must-not-apply"));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Password_Reset_Tokens WHERE User_ID=@id", new { id = d.MemberAUserId });
        }
    }

    [Fact]
    public async Task Deleted_account_with_the_same_address_does_not_block_the_recovery_of_the_active_one()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var deleted = Math.Min(d.MemberAUserId, d.OutsiderBUserId);
        var active = Math.Max(d.MemberAUserId, d.OutsiderBUserId);
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@active", new { active });
        // A unique key can forbid equal addresses. The space keeps the rows apart, but the lookup trims it.
        await c.ExecuteAsync(
            "UPDATE dbo.Users SET Mail=@stored,Is_Delete=1,Is_Active=0 WHERE ID=@deleted",
            new { stored = " " + email, deleted });
        var repo = new ForgotPasswordRepository(Config(sql.Configuration));
        try
        {
            Assert.Equal(active, (await repo.GetUserByEmailAsync(email!.Trim().ToLowerInvariant()))!.UserId);
            await repo.CreateCodeAsync(active, email!, "813429", TurkeyTime.Now.AddMinutes(5));
            Assert.Equal(active, await repo.VerifyCodeAsync(email!, "813429", "synthetic-reset", TurkeyTime.Now.AddMinutes(15)));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Password_Reset_Tokens WHERE User_ID=@active", new { active });
        }
    }

    [Fact]
    public async Task Concurrent_verify_and_reset_are_single_use()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = d.MemberAUserId });
        var repo = new ForgotPasswordRepository(Config(sql.Configuration));
        try
        {
            await repo.CreateCodeAsync(d.MemberAUserId, email!, "813429", TurkeyTime.Now.AddMinutes(5));
            var verified = await Task.WhenAll(Enumerable.Range(0, 12)
                .Select(async i => (Id: await repo.VerifyCodeAsync(
                    email!,
                    "813429",
                    "synthetic-reset-" + i,
                    TurkeyTime.Now.AddMinutes(15)), Token: "synthetic-reset-"
                    + i)));
            var winner = Assert.Single(verified.Where(x => x.Id.HasValue));
            var reset = await Task.WhenAll(Enumerable.Range(0, 12)
                .Select(i => repo.CompletePasswordResetAsync(email!, winner.Token, "synthetic-password-hash-" + i)));
            Assert.Single(reset.Where(x => x is null));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Password_Reset_Tokens WHERE User_ID=@id", new { id = d.MemberAUserId });
        }
    }

    [Fact]
    public async Task Key_rotation_accepts_retained_key_and_purpose_user_binding_rejects_copied_fingerprint()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = d.MemberAUserId });
        var other = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = d.OutsiderBUserId });
        var writer = new ForgotPasswordRepository(Config(sql.Configuration));
        var rotated = new ForgotPasswordRepository(Config(sql.Configuration, "next"));
        try
        {
            await writer.CreateCodeAsync(d.MemberAUserId, email!, "813429", TurkeyTime.Now.AddMinutes(5));
            await c.ExecuteAsync("""
                INSERT dbo.Password_Reset_Tokens(User_ID,Email,Code,CodeFingerprint,Expires_At)
                SELECT @id,@other,'',CodeFingerprint,Expires_At
                FROM dbo.Password_Reset_Tokens
                WHERE User_ID=@source
                """, new { id = d.OutsiderBUserId, other, source = d.MemberAUserId });
            Assert.Null(await rotated.VerifyCodeAsync(other!, "813429", "synthetic", TurkeyTime.Now.AddMinutes(15)));
            Assert.Equal(d.MemberAUserId, await rotated.VerifyCodeAsync(email!, "813429", "synthetic", TurkeyTime.Now.AddMinutes(15)));
            await c.ExecuteAsync(
                "UPDATE dbo.Password_Reset_Tokens SET ResetTokenFingerprint=CodeFingerprint WHERE User_ID=@id",
                new { id = d.MemberAUserId });
            Assert.NotNull(await rotated.CompletePasswordResetAsync(email!, "813429", "must-not-apply"));
        }
        finally
        {
            await c.ExecuteAsync(
                "DELETE dbo.Password_Reset_Tokens WHERE User_ID IN(@a,@b)",
                new { a = d.MemberAUserId, b = d.OutsiderBUserId });
        }
    }

    [Fact]
    public async Task Expired_challenges_and_legacy_plaintext_are_denied_by_default_but_explicit_drain_can_consume()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = d.MemberAUserId });
        var repo = new ForgotPasswordRepository(Config(sql.Configuration));
        try
        {
            await repo.CreateCodeAsync(d.MemberAUserId, email!, "813429", TurkeyTime.Now.AddMinutes(-1));
            Assert.Null(await repo.VerifyCodeAsync(email!, "813429", "synthetic", TurkeyTime.Now.AddMinutes(15)));
            await c.ExecuteAsync("""
                DELETE dbo.Password_Reset_Tokens
                WHERE User_ID=@id;
                INSERT dbo.Password_Reset_Tokens(User_ID,Email,Code,Expires_At)
                VALUES(@id,@email,'813429',@expiry)
                """, new { id = d.MemberAUserId, email, expiry = TurkeyTime.Now.AddMinutes(5) });
            Assert.Null(await repo.VerifyCodeAsync(email!, "813429", "synthetic", TurkeyTime.Now.AddMinutes(15)));
            var drain = new ForgotPasswordRepository(Config(sql.Configuration, legacy: true));
            Assert.Equal(d.MemberAUserId, await drain.VerifyCodeAsync(email!, "813429", "synthetic", TurkeyTime.Now.AddMinutes(15)));
            Assert.Null(await drain.CompletePasswordResetAsync(email!, "synthetic", "synthetic-password-hash"));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Password_Reset_Tokens WHERE User_ID=@id", new { id = d.MemberAUserId });
        }
    }
}
