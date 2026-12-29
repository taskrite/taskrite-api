using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Infrastructure.Messaging;

internal static class MessageRetryPolicy
{
    private const int MaxBackoffSeconds = 30;

    /// <summary>How long to wait before the message goes back to its queue; null sends it to the dead-letter queue.</summary>
    public static TimeSpan? Delay(object? message, Exception error, int retryCount, int maxRetries, DateTime nowUtc)
    {
        if (message is SendEmailMessage email)
            return EmailRetryPolicy.Delay(email, error, retryCount, maxRetries, nowUtc);

        // A message that could not be read will not become readable.
        var isPermanent = message is null || error is MessageDeliveryException { IsPermanent: true };
        return isPermanent || retryCount >= maxRetries ? null : Backoff(retryCount);
    }

    public static TimeSpan Backoff(int retryCount) => TimeSpan.FromSeconds(Math.Min(MaxBackoffSeconds, Math.Pow(2, retryCount + 1)));
}
