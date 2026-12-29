namespace TaskRite.Api.Application.Messaging;

public sealed class NotificationOutboxUnavailableException() : Exception("notification_outbox_unavailable");

/// <summary>The values are stored in the State column.</summary>
public enum NotificationOutboxState : byte { Pending, Claimed, Completed, NeedsReview }

/// <summary>What a notification is about. The scope is also its identity: the same scope is the same event.</summary>
public sealed record NotificationOutboxScope(int AccountId, int ProductId, string EventType, int AggregateId, string OperationId);

public sealed record NotificationOutboxLease(
    Guid EventId,
    Guid LeaseToken,
    long LeaseGeneration,
    int AttemptCount,
    int AccountId,
    int ProductId,
    string EventType,
    int SchemaVersion,
    int AggregateId,
    string OperationId,
    string Payload,
    byte[] PayloadHash);
