using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Messages pinned for everyone in a conversation.</summary>
public interface IChatMessagePinService
{
    Task<ChatResult<List<PinnedMessageResponse>>> GetPinnedMessagesAsync(ChatCaller caller, int groupId, CancellationToken cancellationToken);
    Task<ChatResult<MessagePinChange>> PinAsync(ChatCaller caller, int messageId, CancellationToken cancellationToken);
    Task<ChatResult<MessagePinChange>> UnpinAsync(ChatCaller caller, int messageId, CancellationToken cancellationToken);
}
