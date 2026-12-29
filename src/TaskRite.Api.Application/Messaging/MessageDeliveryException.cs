namespace TaskRite.Api.Application.Messaging;

public enum DeliveryOutcome { Accepted, TransientFailure, PermanentFailure, Unknown }

/// <summary>Sanitized outcome. No inner transport exception, token, recipient or payload.</summary>
public sealed class MessageDeliveryException : Exception
{
    public DeliveryOutcome Outcome { get; }
    public bool IsPermanent => Outcome != DeliveryOutcome.TransientFailure;
    public TimeSpan? RetryAfter { get; }
    public MessageDeliveryException(bool isPermanent)
        : this(isPermanent ? DeliveryOutcome.PermanentFailure : DeliveryOutcome.TransientFailure) { }
    public MessageDeliveryException(DeliveryOutcome outcome, TimeSpan? retryAfter = null)
        : base("Message delivery was not confirmed.")
    {
        if (outcome == DeliveryOutcome.Accepted)
            throw new ArgumentException("Accepted is not a failure.", nameof(outcome));
        Outcome = outcome;
        RetryAfter = retryAfter is { } delay && delay > TimeSpan.Zero ? delay : null;
    }
}
