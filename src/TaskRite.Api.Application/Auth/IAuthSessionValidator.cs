using System.Security.Claims;

namespace TaskRite.Api.Application.Auth;

public interface IAuthSessionValidator
{
    Task<bool> IsActiveAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken = default);
    Task RevokeAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default);
    // Drops a locally cached "active" decision, e.g. when another API instance revoked the session.
    void EvictCachedSession(int userId, Guid sessionId) { }
    // Revokes the given sessions of this user (never another user's) and returns how many were still active.
    Task<int> RevokeUserSessionsAsync(int userId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default) => Task.FromResult(0);
}

// Notified after RevokeAsync committed; the realtime layer forwards it to other API instances.
public interface ISessionRevocationListener
{
    Task SessionRevokedAsync(int userId, Guid sessionId, CancellationToken cancellationToken);
}
