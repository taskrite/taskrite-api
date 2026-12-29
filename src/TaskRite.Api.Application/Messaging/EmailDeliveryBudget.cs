using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Application.Messaging;

/// <summary>One send per queue attempt. No nested application retry. All times are UTC.</summary>
public static class EmailDeliveryBudget
{
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan QueueLifetime = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ExpiryMargin = TimeSpan.FromSeconds(5);
    public static DateTime Deadline(SendEmailMessage message)
    {
        var deadline = message.CreatedAtUtc + QueueLifetime;
        if (message.ExpiresAtUtc is { } expiry && expiry - ExpiryMargin < deadline)
            deadline = expiry - ExpiryMargin;
        return deadline;
    }
    public static TimeSpan Remaining(SendEmailMessage message, DateTime nowUtc)
    {
        // Queue age caps RETRIES, not the initial delivery of ordinary invitations/notifications.
        // Only expiring codes must be discarded before the first send when the queue was delayed.
        var remaining = message.ExpiresAtUtc is { } expiry ? expiry - ExpiryMargin - nowUtc : AttemptTimeout;
        if (remaining <= TimeSpan.Zero)
            throw new MessageDeliveryException(DeliveryOutcome.PermanentFailure);
        return remaining < AttemptTimeout ? remaining : AttemptTimeout;
    }
}
