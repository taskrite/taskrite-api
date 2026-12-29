using System.Text.Json.Serialization;
namespace TaskRite.Api.Application.Messaging.Contracts;

public sealed record CreateNotificationMessage
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SupportTicketId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CalendarReminderDeliveryId { get; init; }
    public NotificationOutboxScope? Outbox { get; init; }
    public Guid MessageId { get; init; } = Guid.NewGuid();
    // Nonempty: targeted recipients, never expanded. Empty + ProductId > 0: product broadcast.
    public IReadOnlyCollection<int> UserIds { get; init; } = Array.Empty<int>();
    public int ProductId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string Category { get; init; } = "notification";
    public string? Icon { get; init; } = "users";
    public string? ActionUrl { get; init; }
    public int? ActorUserId { get; init; }
    public string? ActorUsername { get; init; }
    public string? ActorDisplayName { get; init; }
    public string? ActorAvatarUrl { get; init; }
    public int? ConversationId { get; init; }
    public int? ChatMessageId { get; init; }
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
}

