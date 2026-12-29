using System.Text.Json.Serialization;
namespace TaskRite.Api.Application.Messaging.Contracts;

public sealed record SendEmailMessage
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CalendarReminderDeliveryId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ExpiresAtUtc { get; init; }
    public bool SuppressPersistence { get; init; }
    public Guid MessageId { get; init; } = Guid.NewGuid();
    public string To { get; init; } = string.Empty;
    public IReadOnlyList<string> Cc { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Bcc { get; init; } = Array.Empty<string>();
    public string? ReplyTo { get; init; }
    public string Subject { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public bool IsHtml { get; init; }
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
    public string? DeliveryKind { get; init; }
    public int? DeliveryEntityId { get; init; }
    public Guid? DeliveryAttemptId { get; init; }
}

