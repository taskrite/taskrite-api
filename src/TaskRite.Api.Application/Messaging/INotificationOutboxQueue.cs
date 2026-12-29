namespace TaskRite.Api.Application.Messaging;

public interface INotificationOutboxQueue
{
    Task<IReadOnlyList<NotificationOutboxLease>> ClaimAsync(int batch, CancellationToken ct);
    Task<bool> CompleteAsync(NotificationOutboxLease lease, CancellationToken ct);
    Task<bool> RetryAsync(NotificationOutboxLease lease, string errorCode, bool permanent, CancellationToken ct);
}
