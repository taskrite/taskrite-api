using TaskRite.Api.Application.Auth;

namespace TaskRite.Api.Hubs;

// Forwards committed session revocations to peer instances (resolved lazily: the lifetime manager
// itself depends on the session validator that owns this listener).
public sealed class RealtimeSessionRevocationListener(IServiceProvider services) : ISessionRevocationListener
{
    public Task SessionRevokedAsync(int userId, Guid sessionId, CancellationToken cancellationToken)
        => services.GetRequiredService<RevocableHubLifetimeManager>().PublishSessionRevokedAsync(userId, sessionId, cancellationToken);
}
