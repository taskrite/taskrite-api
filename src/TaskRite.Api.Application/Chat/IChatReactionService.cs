using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Application.Chat;

public interface IChatReactionService
{
    Task<ChatResult<ActionResponseDto>> ToggleAsync(ChatCaller caller, ToggleReactionDto dto);
    Task<ChatResult<List<MessageReactionGroup>>> GetReactionsAsync(ChatCaller caller, int messageId);
}
