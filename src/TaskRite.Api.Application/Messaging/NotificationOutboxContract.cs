using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Application.Messaging;

/// <summary>The rules of the first outbox format: its settings, the identity of an event and the form of its payload.</summary>
public static class NotificationOutboxContract
{
    public const string ProducerFlag = "Notifications:TransactionalOutbox:Enabled";
    public const string DispatcherFlag = "Notifications:OutboxDispatcher:Enabled";
    public const int SchemaVersion = 1;

    // Local safety defaults; these are NOT an approved production retention policy.
    public const int AttemptBudget = 8;
    private const int MaxBackoffSeconds = 300;

    private const int MaxRecipients = 512;
    private const int MaxPayloadLength = 65536;

    /// <summary>Only records that a task was deleted: it has no recipients and is never published.</summary>
    internal const string TaskDeletedAudit = "task-deleted-audit";
    private const string SupportTicket = "support-ticket";

    public static readonly string[] EventTypes =
    [
        "task-assigned", "task-unassigned", "chat-mention", TaskDeletedAudit,
        SupportTicket, "support-ticket-reply", "delivery-followup-request", "delivery-followup-reminder"
    ];

    /// <summary>A missing setting is off; an unreadable one stops the caller instead of being taken as off.</summary>
    public static bool Flag(string? value)
    {
        if (value is null)
            return false;
        return bool.TryParse(value, out var enabled) ? enabled : throw new NotificationOutboxUnavailableException();
    }

    // Validate before host startup; readiness still verifies actual schema and worker observation.
    public static void RequireCompatibleCapabilities(string? producerValue, string? dispatcherValue, string? taskCasValue, string? durableChatValue)
    {
        var producer = Flag(producerValue);
        var dispatcher = Flag(dispatcherValue);
        if (producer != dispatcher || (producer && (!Flag(taskCasValue) || !Flag(durableChatValue))))
            throw new NotificationOutboxUnavailableException();
    }

    public static byte[] Identity(NotificationOutboxScope scope)
    {
        if (scope.AccountId <= 0 || scope.ProductId <= 0 || scope.AggregateId <= 0
            || !EventTypes.Contains(scope.EventType)
            || !Regex.IsMatch(scope.OperationId ?? "", "^[A-Za-z0-9:.-]{1,128}$"))
            throw new NotificationOutboxUnavailableException();

        return SHA256.HashData(Encoding.UTF8.GetBytes($"notification-outbox/v1|{scope.AccountId}|{scope.ProductId}|{scope.EventType}|{scope.AggregateId}|{scope.OperationId}"));
    }

    public static Guid EventId(NotificationOutboxScope scope) => new(Identity(scope).AsSpan(0, 16));

    /// <summary>The one form in which a message is stored and hashed, so that a retry of the same event gives the same bytes.</summary>
    public static CreateNotificationMessage Canonical(CreateNotificationMessage message, NotificationOutboxScope scope)
    {
        var id = EventId(scope);
        if (!MatchesTicketScope(message, scope) || !HasValidContent(message) || !HasInternalAction(message.ActionUrl))
            throw new NotificationOutboxUnavailableException();

        var users = message.UserIds.Distinct().Order().ToArray();
        var needsRecipients = scope.EventType != TaskDeletedAudit;
        if (users.Any(userId => userId <= 0) || users.Length > 0 != needsRecipients)
            throw new NotificationOutboxUnavailableException();

        return message with { MessageId = id, Outbox = scope, UserIds = users, CreatedAtUtc = DateTime.UnixEpoch };
    }

    private static bool MatchesTicketScope(CreateNotificationMessage message, NotificationOutboxScope scope)
        => scope.EventType == SupportTicket
            ? message.SupportTicketId == scope.AggregateId && message.Icon == SupportTicket
            : message.SupportTicketId is null;

    private static bool HasValidContent(CreateNotificationMessage message)
        => message.ProductId == 0
            && message.UserIds is { Count: <= MaxRecipients }
            && message.Title is { Length: <= 200 }
            && message.Content is { Length: <= 2000 }
            && message.ActorUsername is null or { Length: <= 100 }
            && message.ActorDisplayName is null or { Length: <= 200 }
            && message.ActorAvatarUrl is null
            && message.Category is "notification" or "mention"
            && message.CreatedAtUtc.Kind != DateTimeKind.Local;

    private static bool HasInternalAction(string? actionUrl)
        => actionUrl is null
            || actionUrl.Length <= 500
                && actionUrl.StartsWith("/crm/", StringComparison.Ordinal)
                && !actionUrl.Contains("://")
                && !actionUrl.Contains('\\');

    public static byte[] PayloadHash(CreateNotificationMessage message) => SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message)));

    /// <summary>Reads the message of a leased row and refuses a payload that does not belong to the row.</summary>
    public static CreateNotificationMessage Decode(NotificationOutboxLease lease)
    {
        try
        {
            if (lease.Payload is null or { Length: > MaxPayloadLength } || lease.PayloadHash is not { Length: SHA256.HashSizeInBytes })
                throw new JsonException();

            var message = JsonSerializer.Deserialize<CreateNotificationMessage>(lease.Payload) ?? throw new JsonException();
            var expected = new NotificationOutboxScope(lease.AccountId, lease.ProductId, lease.EventType, lease.AggregateId, lease.OperationId);
            if (lease.SchemaVersion != SchemaVersion || message.Outbox != expected || message.MessageId != lease.EventId)
                throw new JsonException();

            var canonical = Canonical(message, expected);
            if (!CryptographicOperations.FixedTimeEquals(PayloadHash(canonical), lease.PayloadHash))
                throw new JsonException();
            return canonical;
        }
        catch (Exception ex) when (ex is JsonException or NotificationOutboxUnavailableException or NotSupportedException)
        {
            throw new NotificationOutboxUnavailableException();
        }
    }

    public static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(MaxBackoffSeconds, 1 << Math.Clamp(attempt, 1, 8)));
}
