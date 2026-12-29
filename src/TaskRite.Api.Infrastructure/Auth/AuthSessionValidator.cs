using System.Data.Common;
using System.Security.Claims;
using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Infrastructure.Admin;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Auth;

public sealed class AuthSessionValidator(IConfiguration configuration, IEnumerable<ISessionRevocationListener>? listeners = null) : IAuthSessionValidator, IDisposable
{
    // Every authenticated request and hub invocation checks the session. A short positive-only cache
    // (Auth:SessionValidationCacheSeconds, 0 = off) removes most of that SQL load. Trade-off: a session
    // revoked by another code path stays usable on this instance for at most the TTL. Negative results
    // and system-admin sessions are never cached; RevokeAsync evicts immediately.
    private readonly TimeSpan _activeCacheTtl = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Auth:SessionValidationCacheSeconds", 0), 0, 30));
    private readonly MemoryCache _activeSessions = new(new MemoryCacheOptions { SizeLimit = 100_000 });

    private static string CacheKey(int userId, Guid session) => $"{userId}:{session:N}";

    public void Dispose() => _activeSessions.Dispose();

    public void EvictCachedSession(int userId, Guid sessionId) => _activeSessions.Remove(CacheKey(userId, sessionId));

    private async Task NotifyRevokedAsync(int userId, Guid session)
    {
        foreach (var listener in listeners ?? [])
        {
            // Revocation already committed; a failed fan-out only falls back to the cache TTL elsewhere.
            try
            { await listener.SessionRevokedAsync(userId, session, CancellationToken.None); }
            catch (Exception) { /* listeners log their own failures; the caller's logout must still succeed */ }
        }
    }

    public async Task RevokeAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        if (principal.Identity?.IsAuthenticated != true || !int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) || !Guid.TryParse(principal.FindFirstValue("sid"), out var session))
            return;
        _activeSessions.Remove(CacheKey(userId, session));
        if (principal.IsInRole("system_admin"))
        {
            await new SystemAdminAuthRepository(configuration).RevokeSessionAsync(userId, session, cancellationToken);
            await NotifyRevokedAsync(userId, session);
            return;
        }
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockUserAsync(connection, transaction, userId, cancellationToken);
        await RevokeSessionTokensAsync(connection, transaction, userId, session, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await NotifyRevokedAsync(userId, session);
    }

    public async Task<int> RevokeUserSessionsAsync(int userId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default)
    {
        var sessions = sessionIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (userId <= 0 || sessions.Length == 0)
            return 0;
        var revoked = new List<Guid>();
        await using (var connection = TaskRiteDatabase.From(configuration).CreateConnection())
        {
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            // Same lock order as RevokeAsync (user row first) so it cannot deadlock with logout or rotation.
            await LockUserAsync(connection, transaction, userId, cancellationToken);
            foreach (var session in sessions)
            {
                var rows = await RevokeSessionTokensAsync(connection, transaction, userId, session, cancellationToken);
                if (rows > 0)
                    revoked.Add(session);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        foreach (var session in revoked)
        {
            _activeSessions.Remove(CacheKey(userId, session));
            await NotifyRevokedAsync(userId, session);
        }
        return revoked.Count;
    }

    private static Task LockUserAsync(DbConnection connection, DbTransaction transaction, int userId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT ID FROM dbo.Users{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE ID=@userId{connection.Dialect().ForUpdate()}",
            new { userId }, transaction, cancellationToken: cancellationToken));

    private static Task<int> RevokeSessionTokensAsync(DbConnection connection, DbTransaction transaction, int userId, Guid session, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(
            $"UPDATE dbo.RefreshTokens SET IsRevoked=1,RevokedAt={TurkeySqlTime.Now} WHERE UserId=@userId AND AuthSessionId=@session AND IsRevoked=0",
            new { userId, session }, transaction, cancellationToken: cancellationToken));

    public async Task<bool> IsActiveAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken = default)
    {
        if (principal?.Identity?.IsAuthenticated != true ||
            !int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub"), out var userId) ||
            !long.TryParse(principal.FindFirstValue("exp"), out var expiry) || expiry <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return false;
        if (!Guid.TryParse(principal.FindFirstValue("sid"), out var session) || session == Guid.Empty)
            return false;
        if (principal.IsInRole("system_admin"))
        {
            await using var adminConnection = TaskRiteDatabase.From(configuration).CreateConnection();
            return await adminConnection.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.System_Admin_RefreshTokens r
                  JOIN dbo.System_Admin_Users u ON u.Id=r.AdminUserId
                  WHERE r.AdminUserId=@userId AND LEFT(r.TokenHash,32)=@key AND r.IsRevoked=0
                    AND r.ExpiresAtUtc>SYSUTCDATETIME() AND u.IsActive=1 AND u.IsDeleted=0)
                THEN 1 ELSE 0 END AS bit)
                """, new { userId, key = session.ToString("N") }, cancellationToken: cancellationToken));
        }
        var cacheKey = CacheKey(userId, session);
        if (_activeCacheTtl > TimeSpan.Zero && _activeSessions.TryGetValue(cacheKey, out _))
            return true;
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        var active = await connection.ExecuteScalarAsync<bool>(new CommandDefinition($"""
            SELECT CAST(CASE WHEN EXISTS(
              SELECT 1 FROM dbo.RefreshTokens r JOIN dbo.Users u ON u.ID=r.UserId
              WHERE r.UserId=@userId AND r.AuthSessionId=@session AND r.IsRevoked=0 AND r.ExpiresAt>{TurkeySqlTime.Now}
                AND r.AuthSecurityVersion=u.AuthSecurityVersion AND u.Is_Delete=0 AND u.Is_Active=1
            ) THEN 1 ELSE 0 END AS bit)
            """, new { userId, session }, cancellationToken: cancellationToken));
        if (active && _activeCacheTtl > TimeSpan.Zero)
        {
            // Never outlive the access token itself.
            var tokenRemaining = DateTimeOffset.FromUnixTimeSeconds(expiry) - DateTimeOffset.UtcNow;
            var ttl = tokenRemaining < _activeCacheTtl ? tokenRemaining : _activeCacheTtl;
            if (ttl > TimeSpan.Zero)
                _activeSessions.Set(cacheKey, true, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl, Size = 1 });
        }
        return active;
    }
}
