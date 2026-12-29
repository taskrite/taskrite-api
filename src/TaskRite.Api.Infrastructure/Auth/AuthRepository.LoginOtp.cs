using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using Dapper;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Auth;

// One-time login codes: only an HMAC verifier is stored, never the code.
public sealed partial class AuthRepository
{
    private const int OtpUserAttemptLimit = 15;
    private static readonly TimeSpan OtpUserAttemptWindow = TimeSpan.FromMinutes(15);

    // Request-scoped proof from a successful claim to subsequent session persistence.
    // Public DTOs remain unchanged; this is never logged or shared across requests.
    private readonly ConcurrentDictionary<int, long> _claimedOtpVersions = new();

    public async Task CreateLoginOtpAsync(int userId, string code, string tempToken, DateTime expiresAt, CancellationToken cancellationToken = default)
    {
        var protection = _loginOtps.Value;
        if (!LoginOtpProtection.IsCode(code))
            throw new ArgumentException("Invalid login challenge material.");
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await LoginOtpStorageSchema.RequireAsync(connection, transaction, cancellationToken);
            await SqlTextStorage.RequireAsync(connection, transaction, cancellationToken, new StoredText("dbo.Login_OTP_Tokens", "Temp_Token", tempToken, "Login request"));
            var activeUser = await LockActiveOtpUserAsync(connection, transaction, userId, cancellationToken);
            if (activeUser == null || activeUser.AuthSecurityVersion < 0)
                throw new InvalidOperationException("Active authentication user required.");
            var verifier = protection.Create(userId, tempToken, code, activeUser.AuthSecurityVersion);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE Login_OTP_Tokens SET Is_Used=1 WHERE User_ID=@userId AND Is_Used=0",
                new { userId }, transaction, cancellationToken: cancellationToken));
            await connection.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO dbo.Login_OTP_Tokens
                  (User_ID,Code,Temp_Token,Expires_At,CodeVerifier,VerifierKeyId,Purpose,AuthSecurityVersion,FailedAttempts,MaxAttempts)
                VALUES
                  (@userId,NULL,@tempToken,{TurkeySqlTime.After(connection.Dialect(), "ttlMs")},@verifier,@keyId,@purpose,@authSecurityVersion,0,@maxAttempts)
                """,
                new
                {
                    userId,
                    tempToken,
                    ttlMs = TurkeySqlTime.Milliseconds(expiresAt),
                    verifier,
                    keyId = protection.ActiveKeyId,
                    purpose = LoginOtpProtection.Purpose,
                    authSecurityVersion = activeUser.AuthSecurityVersion,
                    maxAttempts = protection.MaxAttempts
                }, transaction, cancellationToken: cancellationToken));
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<int?> ClaimLoginOtpAsync(string tempToken, string code, CancellationToken cancellationToken = default)
    {
        var protection = _loginOtps.Value;
        if (!LoginOtpProtection.IsCode(code) || string.IsNullOrEmpty(tempToken) || tempToken.Length > 256)
            return null;
        var limiter = _rateLimiter ?? throw new InvalidOperationException("Distributed OTP admission is required.");
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await LoginOtpStorageSchema.RequireAsync(connection, null, cancellationToken);
        var userId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT User_ID FROM dbo.Login_OTP_Tokens WHERE Temp_Token=@tempToken AND Is_Used=0",
            new { tempToken }, cancellationToken: cancellationToken));
        if (!userId.HasValue)
            return null;
        var admission = await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLoginOtpUser,
            new[] { new RateLimitDimension("userId", userId.Value.ToString(CultureInfo.InvariantCulture)) }, OtpUserAttemptLimit, OtpUserAttemptWindow, cancellationToken);
        if (!admission.IsAllowed)
            return null;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // All replacement/verification paths lock User first, then challenge: one lock order.
        var activeUser = await LockActiveOtpUserAsync(connection, transaction, userId.Value, cancellationToken);
        if (activeUser == null || activeUser.AuthSecurityVersion < 0)
            return null;
        var d = _database.Dialect;
        var challenge = await connection.QuerySingleOrDefaultAsync<LoginOtpRow>(new CommandDefinition($"""
            SELECT ID, User_ID UserId, Temp_Token TempToken, CodeVerifier, VerifierKeyId, Purpose, AuthSecurityVersion
            FROM dbo.Login_OTP_Tokens{d.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Temp_Token=@tempToken AND User_ID=@userId AND Is_Used=0
              AND FailedAttempts>=0 AND MaxAttempts BETWEEN 1 AND 10 AND FailedAttempts<MaxAttempts
              AND Purpose='login' AND CodeVerifier IS NOT NULL AND VerifierKeyId IS NOT NULL
              AND AuthSecurityVersion=@authSecurityVersion
              AND Expires_At>{TurkeySqlTime.Now}{d.ForUpdate()}
            """, new { tempToken, userId, authSecurityVersion = activeUser.AuthSecurityVersion }, transaction, cancellationToken: cancellationToken));
        if (challenge == null || challenge.AuthSecurityVersion != activeUser.AuthSecurityVersion || !string.Equals(challenge.TempToken, tempToken, StringComparison.Ordinal))
            return null;
        var matches = protection.Verify(challenge.VerifierKeyId, challenge.Purpose, challenge.UserId, tempToken, code, challenge.CodeVerifier, challenge.AuthSecurityVersion);
        // The row and user locks are held across HMAC comparison and this guarded update.
        // Recheck expiration at the mutation boundary; equality is expired.
        var affected = await connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.Login_OTP_Tokens
            SET FailedAttempts=FailedAttempts+CASE WHEN @matches=1 THEN 0 ELSE 1 END,
                Is_Used=CASE WHEN @matches=1 OR FailedAttempts+1>=MaxAttempts THEN 1 ELSE 0 END
            WHERE ID=@id AND User_ID=@userId AND Is_Used=0 AND FailedAttempts<MaxAttempts
              AND AuthSecurityVersion=@authSecurityVersion
              AND Expires_At>{TurkeySqlTime.Now}
            """, new { id = challenge.ID, userId, matches, authSecurityVersion = activeUser.AuthSecurityVersion }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        if (!(matches && affected == 1))
            return null;
        _claimedOtpVersions[userId.Value] = challenge.AuthSecurityVersion;
        return userId;
    }

    public async Task<AuthOtpUserRecord?> GetOtpUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        var expectedVersion = ClaimedOtpVersion(userId);
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<AuthOtpUserRecord>(new CommandDefinition(@"
            SELECT
                ID AS UserId,
                Username,
                Role_ID AS RoleId,
                ISNULL(Name, '') AS Name,
                ISNULL(Mail, '') AS Email
            FROM dbo.Users
            WHERE ID = @UserId
              AND Is_Delete = 0
              AND Is_Active = 1
              AND (@expectedVersion IS NULL OR AuthSecurityVersion=@expectedVersion)",
            new { UserId = userId, expectedVersion }, cancellationToken: cancellationToken));
    }

    /// <summary>Security version proven by a claim in this request; null when no code was claimed.</summary>
    private long? ClaimedOtpVersion(int userId)
        => _claimedOtpVersions.TryGetValue(userId, out var claimedVersion) ? claimedVersion : null;

    private static Task<OtpUserState?> LockActiveOtpUserAsync(DbConnection connection, IDbTransaction transaction, int userId, CancellationToken cancellationToken)
        => connection.QuerySingleOrDefaultAsync<OtpUserState>(new CommandDefinition(
            $"SELECT ID UserId,AuthSecurityVersion FROM dbo.Users{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE ID=@userId AND Is_Delete=0 AND Is_Active=1 AND IsEmailVerified=1{connection.Dialect().ForUpdate()}",
            new { userId }, transaction, cancellationToken: cancellationToken));

    private sealed class LoginOtpRow
    {
        public long ID { get; set; }
        public int UserId { get; set; }
        public string TempToken { get; set; } = "";
        public byte[]? CodeVerifier { get; set; }
        public string? VerifierKeyId { get; set; }
        public string Purpose { get; set; } = "";
        public long AuthSecurityVersion { get; set; }
        public override string ToString() => nameof(LoginOtpRow);
    }

    private sealed class OtpUserState
    {
        public int UserId { get; set; }
        public long AuthSecurityVersion { get; set; }
    }
}
