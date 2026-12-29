using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Message history, and changes the author makes to their own messages.</summary>
public interface IChatMessageService
{
    Task<ChatResult<ChatMessagePage>> GetMessagesAsync(ChatCaller caller, int groupId, int? beforeMessageId, int pageSize);
    Task<ChatResult<ChatMessageChange>> EditAsync(ChatCaller caller, int messageId, EditChatMessageDto dto);
    Task<ChatResult<ChatMessageChange>> DeleteAsync(ChatCaller caller, int messageId);
}
