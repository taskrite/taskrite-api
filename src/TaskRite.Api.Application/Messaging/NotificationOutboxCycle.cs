using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Application.Messaging;

/// <summary>One pass over the outbox. The queue owns locking and leases, the dispatcher publishes at least once.</summary>
public sealed class NotificationOutboxCycle(INotificationOutboxQueue queue, INotificationDispatcher publisher)
{
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(20);

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var claimed = await queue.ClaimAsync(1, ct);
        foreach (var lease in claimed)
        {
            ct.ThrowIfCancellationRequested();
            CreateNotificationMessage message;
            try
            {
                message = NotificationOutboxContract.Decode(lease);
            }
            catch (NotificationOutboxUnavailableException)
            {
                await ReleaseAsync(lease, "payload_contract", permanent: true, ct);
                continue;
            }

            await PublishAsync(lease, message, ct);
        }

        return claimed.Count;
    }

    private async Task PublishAsync(NotificationOutboxLease lease, CreateNotificationMessage message, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PublishTimeout);
            if (lease.EventType != NotificationOutboxContract.TaskDeletedAudit)
                await publisher.DispatchAsync(message, timeout.Token);
            // Completion failure is visible. An ACK is not persisted by merely expiring a lease.
            if (!await queue.CompleteAsync(lease, ct))
                throw new NotificationOutboxUnavailableException();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var permanent = ex is MessageDeliveryException { IsPermanent: true };
            await ReleaseAsync(lease, permanent ? "consumer_contract" : "delivery_or_ack_unknown", permanent, ct);
        }
    }

    private async Task ReleaseAsync(NotificationOutboxLease lease, string errorCode, bool permanent, CancellationToken ct)
    {
        if (!await queue.RetryAsync(lease, errorCode, permanent, ct))
            throw new NotificationOutboxUnavailableException();
    }
}
