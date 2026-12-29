using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Infrastructure.Messaging;

internal static class EmailRetryPolicy
{
    public static TimeSpan? Delay(SendEmailMessage message, Exception error, int retryCount, int maxRetries, DateTime nowUtc)
    {
        // Unknown exceptions from a non-idempotent email operation are not safe to replay.
        if (error is not MessageDeliveryException { Outcome: DeliveryOutcome.TransientFailure } failure ||
            retryCount < 0 || retryCount >= Math.Min(3, maxRetries))
            return null;
        var delay = MessageRetryPolicy.Backoff(retryCount);
        if (failure.RetryAfter is { } requested && requested > delay)
            delay = requested;
        var available = EmailDeliveryBudget.Deadline(message) - nowUtc - EmailDeliveryBudget.AttemptTimeout;
        return delay < available ? delay : null;
    }
}
