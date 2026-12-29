using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Messages.Models;

public class NotificationDto
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = string.Empty;

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = string.Empty;

    [JsonPropertyName("actionUrl")]
    public string ActionUrl { get; set; } = string.Empty;

    [JsonPropertyName("timestamp")]
    public DateTime Timestamp { get; set; }

    [JsonPropertyName("isRead")]
    public bool IsRead { get; set; } = false;

    [JsonPropertyName("actorUserId")]
    public int? ActorUserId { get; set; }

    [JsonPropertyName("actorUsername")]
    public string? ActorUsername { get; set; }

    [JsonPropertyName("actorDisplayName")]
    public string? ActorDisplayName { get; set; }

    [JsonPropertyName("actorAvatarUrl")]
    public string? ActorAvatarUrl { get; set; }

    [JsonPropertyName("conversationId")]
    public int? ConversationId { get; set; }

    [JsonPropertyName("messageId")]
    public int? MessageId { get; set; }
}
