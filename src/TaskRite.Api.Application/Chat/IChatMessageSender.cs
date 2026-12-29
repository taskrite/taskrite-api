using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Saves a message, notifies the people it mentions and publishes it to the conversation.</summary>
public interface IChatMessageSender
{
    Task<ChatSendOutcome> SendAsync(ChatCaller caller, SendMessageDto dto, CancellationToken cancellationToken);
}

/// <summary>
/// Result of a send. <paramref name="Durability"/> names the path that handled the message and
/// <paramref name="Replayed"/> tells whether a durable retry found the message already saved;
/// both are null when the request did not get that far.
/// </summary>
public sealed record ChatSendOutcome(
    ChatResult<ChatMessageResponseDto> Result,
    string? Durability = null,
    bool? Replayed = null)
{
    public const string Legacy = "legacy";
    public const string DurableV1 = "durable-v1";
}
