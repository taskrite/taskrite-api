using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.ForgotPassword.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.ForgotPassword;

public sealed class ForgotPasswordRepository : IForgotPasswordRepository
{
    // Every query must find the same account: a deleted or inactive one can carry the same address.
    private const string ActiveAccountWithEmail = "LOWER(LTRIM(RTRIM(Mail)))=@email AND (Is_Delete=0 OR Is_Delete IS NULL) AND Is_Active=1";

    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;

    public ForgotPasswordRepository(IConfiguration configuration)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<ForgotPasswordUser?> GetUserByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await SqlTextStorage.RequireAsync(connection, null, cancellationToken, new StoredText("dbo.Users", "Mail", email, "Email", true), new StoredText("dbo.Password_Reset_Tokens", "Email", email, "Email", true));
        var d = _database.Dialect;
        return await connection.QueryFirstOrDefaultAsync<ForgotPasswordUser>(new CommandDefinition($@"
            SELECT
                u.ID AS UserId,
                CASE WHEN up.Name IS NULL OR up.Surname IS NULL THEN '' ELSE LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))) END AS Name
            FROM (SELECT{d.Top("1")}ID FROM dbo.Users WHERE {ActiveAccountWithEmail} ORDER BY ID{d.Limit("1")}) u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID",
            new { email }, cancellationToken: cancellationToken));
    }

    private static async Task<int?> LockUserAsync(DbConnection c, DbTransaction tx, string email, int? requiredId, CancellationToken ct)
    {
        var d = c.Dialect();
        // Routing only; revalidate the active account under a primary-key row lock before touching challenges.
        var candidate = requiredId ?? await c.QueryFirstOrDefaultAsync<int?>(new CommandDefinition(
            $"SELECT{d.Top("1")}ID FROM dbo.Users WHERE {ActiveAccountWithEmail} ORDER BY ID{d.Limit("1")}", new { email }, tx, cancellationToken: ct));
        if (candidate is null)
            return null;
        return await c.QueryFirstOrDefaultAsync<int?>(new CommandDefinition($"""
            SELECT ID FROM dbo.Users{d.Hint("UPDLOCK,HOLDLOCK")}
            WHERE ID=@candidate AND {ActiveAccountWithEmail}{d.ForUpdate()}
            """, new { email, candidate }, tx, cancellationToken: ct));
    }

    public async Task CreateCodeAsync(int userId, string email, string code, DateTime expiresAt, CancellationToken cancellationToken = default)
    {
        var policy = new RecoverySecretFingerprintPolicy(_configuration);
        email = email.Trim().ToLowerInvariant();
        await using var c = _database.CreateConnection();
        await c.OpenAsync(cancellationToken);
        await using var tx = await c.BeginTransactionAsync(cancellationToken);
        await SqlTextStorage.RequireAsync(c, tx, cancellationToken, new StoredText("dbo.Password_Reset_Tokens", "Email", email, "Email", true), new StoredText("dbo.Password_Reset_Tokens", "Code", code, "Verification code"));
        if (!LoginOtpProtection.IsCode(code))
            throw new ArgumentException("Invalid recovery code.");
        if (await LockUserAsync(c, tx, email, userId, cancellationToken) is null)
            throw new InvalidOperationException("Recovery account unavailable.");
        var fingerprint = policy.ForWrite("recovery-code", userId, email, code);
        await c.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.Password_Reset_Tokens SET Is_Code_Used=1,Is_Reset_Used=1 WHERE User_ID=@userId AND Is_Reset_Used=0;
            INSERT INTO dbo.Password_Reset_Tokens(User_ID,Email,Code,CodeFingerprint,Expires_At) VALUES(@userId,@email,'',@fingerprint,{TurkeySqlTime.After(_database.Dialect, "ttlMs")});
            """, new { userId, email, fingerprint, ttlMs = TurkeySqlTime.Milliseconds(expiresAt) }, tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<ForgotPasswordSmtpSettings?> GetActiveSmtpSettingsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<ForgotPasswordSmtpSettings>(new CommandDefinition($@"
            SELECT{_database.Dialect.Top("1")}
                Host,
                Port,
                Username,
                Password,
                Enable_Ssl AS EnableSsl,
                From_Email AS FromEmail,
                From_Name AS FromName
            FROM dbo.Smtp_Settings
            WHERE Is_Deleted = 0 AND Is_Active = 1
            ORDER BY ID DESC{_database.Dialect.Limit("1")}",
            cancellationToken: cancellationToken));
    }

    public async Task<int?> VerifyCodeAsync(string email, string code, string resetToken, DateTime resetExpiry, CancellationToken cancellationToken = default)
    {
        var policy = new RecoverySecretFingerprintPolicy(_configuration);
        email = email.Trim().ToLowerInvariant();
        await using var c = _database.CreateConnection();
        await c.OpenAsync(cancellationToken);
        await using var tx = await c.BeginTransactionAsync(cancellationToken);
        await SqlTextStorage.RequireAsync(c, tx, cancellationToken, new StoredText("dbo.Password_Reset_Tokens", "Email", email, "Email", true), new StoredText("dbo.Password_Reset_Tokens", "Code", code, "Verification code"), new StoredText("dbo.Password_Reset_Tokens", "Reset_Token", resetToken, "Reset request"));
        var userId = await LockUserAsync(c, tx, email, null, cancellationToken);
        if (userId is null || !LoginOtpProtection.IsCode(code))
            return null;
        var codeKeys = policy.ForLookup("recovery-code", userId.Value, email, code);
        var resetKey = policy.ForWrite("password-reset", userId.Value, email, resetToken);
        var d = _database.Dialect;
        // The user lock orders all requests for this account, so only one of them finds the unused code.
        var claimed = await c.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.Password_Reset_Tokens SET Is_Code_Used=1,Reset_Token=NULL,ResetTokenFingerprint=@resetKey,Expires_At={TurkeySqlTime.After(d, "resetTtlMs")}
            WHERE ID=(SELECT{d.Top("1")}ID FROM dbo.Password_Reset_Tokens{d.Hint("UPDLOCK,HOLDLOCK")}
                WHERE User_ID=@userId AND LOWER(LTRIM(RTRIM(Email)))=@email AND Is_Code_Used=0 AND Is_Reset_Used=0
                AND Expires_At>{TurkeySqlTime.Now}
                AND (CodeFingerprint IN @codeKeys OR (@legacy=1 AND CodeFingerprint IS NULL AND Code=@code)) ORDER BY ID DESC{d.Limit("1")}{d.ForUpdate()})
            """, new { userId, email, codeKeys, code, legacy = policy.AllowLegacyNow, resetKey, resetTtlMs = TurkeySqlTime.Milliseconds(resetExpiry) }, tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
        return claimed == 1 ? userId : null;
    }

    private static async Task<bool> ClaimAsync(DbConnection c, DbTransaction tx, RecoverySecretFingerprintPolicy policy, int userId, string email, string resetToken, CancellationToken ct)
    {
        var keys = policy.ForLookup("password-reset", userId, email, resetToken);
        var d = c.Dialect();
        return await c.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.Password_Reset_Tokens SET Is_Reset_Used=1
            WHERE ID=(SELECT{d.Top("1")}ID FROM dbo.Password_Reset_Tokens{d.Hint("UPDLOCK,HOLDLOCK")}
                WHERE User_ID=@userId AND LOWER(LTRIM(RTRIM(Email)))=@email AND Is_Code_Used=1 AND Is_Reset_Used=0
                AND Expires_At>{TurkeySqlTime.Now}
                AND (ResetTokenFingerprint IN @keys OR (@legacy=1 AND ResetTokenFingerprint IS NULL AND Reset_Token=@resetToken)) ORDER BY ID DESC{d.Limit("1")}{d.ForUpdate()})
            """, new { userId, email, keys, resetToken, legacy = policy.AllowLegacyNow }, tx, cancellationToken: ct)) == 1;
    }

    public async Task<string?> CompletePasswordResetAsync(string email, string resetToken, string passwordHash, CancellationToken cancellationToken = default)
    {
        var policy = new RecoverySecretFingerprintPolicy(_configuration);
        email = email.Trim().ToLowerInvariant();
        await using var c = _database.CreateConnection();
        await c.OpenAsync(cancellationToken);
        await using var tx = await c.BeginTransactionAsync(cancellationToken);
        await SqlTextStorage.RequireAsync(c, tx, cancellationToken, new StoredText("dbo.Password_Reset_Tokens", "Email", email, "Email", true), new StoredText("dbo.Password_Reset_Tokens", "Reset_Token", resetToken, "Reset request"), new StoredText("dbo.Users", "Password", passwordHash, "Credential"));
        var userId = await LockUserAsync(c, tx, email, null, cancellationToken);
        if (userId is null || !await ClaimAsync(c, tx, policy, userId.Value, email, resetToken, cancellationToken))
            return "Invalid or expired recovery request.";
        // The existing Users critical-change trigger revokes all sessions in this same transaction.
        var rows = await c.ExecuteAsync(new CommandDefinition("UPDATE dbo.Users SET Password=@passwordHash WHERE ID=@userId AND (Is_Delete=0 OR Is_Delete IS NULL) AND Is_Active=1", new { passwordHash, userId }, tx, cancellationToken: cancellationToken));
        if (rows != 1)
            return "Invalid or expired recovery request.";
        await tx.CommitAsync(cancellationToken);
        return null;
    }
}
