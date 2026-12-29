namespace TaskRite.Api.Application.Messages.Models;

public class MessageDto
{
    public int id { get; set; }
    public int userId { get; set; }
    public string title { get; set; } = string.Empty;
    public string content { get; set; } = string.Empty;
    public string category { get; set; } = "notification";
    public bool isRead { get; set; }
    public string timestamp { get; set; } = string.Empty;
    public string? actionUrl { get; set; }
    public string? icon { get; set; }
    public int? actorUserId { get; set; }
    public string? actorUsername { get; set; }
    public string? actorDisplayName { get; set; }
    public string? actorAvatarUrl { get; set; }
    public int? conversationId { get; set; }
    public int? messageId { get; set; }
}

public sealed class MessageCountResponseDto
{
    public int Count { get; init; }
}

public sealed class MessageSuccessResponseDto
{
    public string Message { get; init; } = string.Empty;
    public bool Success { get; init; }
}

