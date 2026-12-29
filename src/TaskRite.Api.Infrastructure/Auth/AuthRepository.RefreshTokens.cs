using System.Data;
using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Auth;

// Refresh-token sessions: creation, rotation with replay containment, and revocation.
public sealed partial class AuthRepository
{
    public async Task<Guid> CreateRefreshTokenAsync(int userId, string token, DateTime expiresAt, string ip, CancellationToken cancellationToken = default)
    {
        var expectedVersion = ClaimedOtpVersion(userId);
        _refreshTokens.RequireWriteLocator(token);
        await using var connection = _database.CreateConnection();
        await RefreshTokenStorageSchema.RequireAsync(connection, null, _refreshTokens, false, cancellationToken);
        await SqlTextStorage.RequireAsync(connection, null, cancellationToken,
            new StoredText("dbo.RefreshTokens", "Token", token, "Session request"),
            new StoredText("dbo.RefreshTokens", "CreatedByIp", ip, "Client address"));
        var session = Guid.NewGuid();
        var rows = await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.RefreshTokens(UserId,Token,ExpiresAt,CreatedByIp,AuthSessionId,AuthSecurityVersion)
            SELECT ID,@token,@expiresAt,@ip,@session,AuthSecurityVersion FROM dbo.Users
            WHERE ID=@userId AND Is_Delete=0 AND Is_Active=1 AND IsEmailVerified=1
              AND (@expectedVersion IS NULL OR AuthSecurityVersion=@expectedVersion)",
            new { userId, token, expiresAt, ip, session, expectedVersion }, cancellationToken: cancellationToken));
        if (rows != 1)
            throw new InvalidOperationException("Active authentication user required.");
        return session;
    }

    public async Task<(AuthRefreshUserRecord? User, bool Revoked)> RotateRefreshTokenAsync(string oldToken, string newToken, DateTime expiresAt, string ip, CancellationToken cancellationToken = default)
    {
        _refreshTokens.RequireWriteLocator(newToken);
        _refreshTokens.RequireLookupLocator(oldToken);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            if (!await RefreshTokenStorageSchema.RequireAsync(connection, transaction, _refreshTokens, _refreshTokens.IsLegacyLocator(oldToken), cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return (null, false);
            }
            await SqlTextStorage.RequireAsync(connection, transaction, cancellationToken,
                new StoredText("dbo.RefreshTokens", "Token", newToken, "Session request"),
                new StoredText("dbo.RefreshTokens", "CreatedByIp", ip, "Client address"));
            var owner = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                "SELECT UserId FROM dbo.RefreshTokens WHERE Token=@oldToken",
                new { oldToken }, transaction, cancellationToken: cancellationToken));
            if (owner == null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return (null, false);
            }
            await LockTokenOwnerAsync(connection, transaction, owner.Value, cancellationToken);
            if (await FindReplayedSessionAsync(connection, transaction, oldToken, owner.Value, cancellationToken) is { } replayedSession)
            {
                await RevokeLiveSessionTokensAsync(connection, transaction, owner.Value, replayedSession, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (null, false);
            }

            var user = await GetRotatableTokenUserAsync(connection, transaction, oldToken, cancellationToken);
            if (user == null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return (null, false);
            }

            var revokedRows = await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.RefreshTokens
                SET IsRevoked = 1,
                    RevokedAt = {TurkeySqlTime.Now}
                WHERE Token = @OldToken
                  AND IsRevoked = 0",
                new { OldToken = oldToken }, transaction, cancellationToken: cancellationToken));

            if (revokedRows == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return (user, false);
            }

            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO dbo.RefreshTokens (UserId, Token, ExpiresAt, CreatedByIp,AuthSessionId,AuthSecurityVersion)
                VALUES (@UserId, @Token, @ExpiresAt, @Ip,@AuthSessionId,@AuthSecurityVersion)",
                new { user.UserId, user.AuthSessionId, user.AuthSecurityVersion, Token = newToken, ExpiresAt = expiresAt, Ip = ip }, transaction, cancellationToken: cancellationToken));

            await transaction.CommitAsync(cancellationToken);
            return (user, true);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public Task<bool> RevokeRefreshTokenAsync(string token, int userId, CancellationToken cancellationToken = default)
        => RevokeSessionAsync(token, userId, cancellationToken);

    public Task<bool> RevokeRefreshTokenAsync(string token, CancellationToken cancellationToken = default)
        => RevokeSessionAsync(token, null, cancellationToken);

    private async Task<bool> RevokeSessionAsync(string token, int? userId, CancellationToken cancellationToken)
    {
        _refreshTokens.RequireLookupLocator(token);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await RefreshTokenStorageSchema.RequireAsync(connection, transaction, _refreshTokens, _refreshTokens.IsLegacyLocator(token), cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }
        var owner = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT UserId FROM dbo.RefreshTokens WHERE Token=@token AND (@userId IS NULL OR UserId=@userId)",
            new { token, userId }, transaction, cancellationToken: cancellationToken));
        if (owner == null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }
        await LockTokenOwnerAsync(connection, transaction, owner.Value, cancellationToken);
        var rows = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.RefreshTokens SET IsRevoked=1,RevokedAt={TurkeySqlTime.Now}
            WHERE UserId=@owner
              AND (AuthSessionId=(SELECT known.AuthSessionId FROM dbo.RefreshTokens known WHERE known.Token=@token AND known.UserId=@owner) OR Token=@token)
              AND IsRevoked=0",
            new { owner, token }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return rows > 0;
    }

    /// <summary>The user row lock orders all writers of that user's tokens.</summary>
    private static Task LockTokenOwnerAsync(DbConnection connection, IDbTransaction transaction, int owner, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT ID FROM dbo.Users{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE ID=@owner{connection.Dialect().ForUpdate()}",
            new { owner }, transaction, cancellationToken: cancellationToken));

    private static Task<Guid?> FindReplayedSessionAsync(DbConnection connection, IDbTransaction transaction, string oldToken, int owner, CancellationToken cancellationToken)
    {
        // A known, unexpired consumed token plus a live successor proves rotation reuse.
        // Logout/security-version revocation leaves no live successor; unknown/expired
        // tokens cannot choose or revoke another family. The user lock orders all writers.
        var d = connection.Dialect();
        return connection.ExecuteScalarAsync<Guid?>(new CommandDefinition($@"
            SELECT rt.AuthSessionId
            FROM dbo.RefreshTokens rt{d.Hint("UPDLOCK,HOLDLOCK")}
            JOIN dbo.Users u ON u.ID=rt.UserId
            WHERE rt.Token=@oldToken AND rt.UserId=@owner AND rt.IsRevoked=1
              AND rt.AuthSessionId IS NOT NULL AND rt.AuthSecurityVersion=u.AuthSecurityVersion
              AND rt.ExpiresAt>{TurkeySqlTime.Now}
              AND u.Is_Delete=0 AND u.Is_Active=1 AND u.IsEmailVerified=1
              AND EXISTS(SELECT 1 FROM dbo.RefreshTokens successor
                WHERE successor.UserId=rt.UserId AND successor.AuthSessionId=rt.AuthSessionId
                  AND successor.Id>rt.Id AND successor.IsRevoked=0
                  AND successor.AuthSecurityVersion=u.AuthSecurityVersion
                  AND successor.ExpiresAt>{TurkeySqlTime.Now}){d.ForUpdate("rt")}",
            new { oldToken, owner }, transaction, cancellationToken: cancellationToken));
    }

    private static Task RevokeLiveSessionTokensAsync(DbConnection connection, IDbTransaction transaction, int owner, Guid session, CancellationToken cancellationToken)
    {
        return connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.RefreshTokens SET IsRevoked=1,
              RevokedAt={TurkeySqlTime.Now}
            WHERE UserId=@owner AND AuthSessionId=@session AND IsRevoked=0",
            new { owner, session }, transaction, cancellationToken: cancellationToken));
    }

    private static Task<AuthRefreshUserRecord?> GetRotatableTokenUserAsync(DbConnection connection, IDbTransaction transaction, string token, CancellationToken cancellationToken)
    {
        var d = connection.Dialect();
        return connection.QueryFirstOrDefaultAsync<AuthRefreshUserRecord>(new CommandDefinition($@"
            SELECT
                rt.UserId AS UserId, rt.AuthSessionId, rt.AuthSecurityVersion,
                u.Username,
                u.Role_ID AS RoleId,
                ISNULL(up.Name, '') AS Name,
                ISNULL(u.Mail, '') AS Email
            FROM dbo.RefreshTokens rt{d.Hint("UPDLOCK,HOLDLOCK")}
            INNER JOIN dbo.Users u ON u.ID = rt.UserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE rt.Token = @Token
              AND rt.IsRevoked = 0
              AND rt.ExpiresAt > {TurkeySqlTime.Now}
              AND rt.AuthSessionId IS NOT NULL AND rt.AuthSecurityVersion=u.AuthSecurityVersion
              AND u.Is_Delete = 0
              AND u.Is_Active = 1
              AND u.IsEmailVerified = 1{d.ForUpdate("rt")}",
            new { Token = token }, transaction, cancellationToken: cancellationToken));
    }
}
