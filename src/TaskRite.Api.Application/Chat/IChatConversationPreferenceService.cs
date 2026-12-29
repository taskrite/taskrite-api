using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>What one person set for their own conversation list: pinned and muted conversations.</summary>
public interface IChatConversationPreferenceService
{
    Task<ChatResult<ConversationPinResponse>> PinAsync(ChatCaller caller, int conversationId, PinConversationRequestDto dto);
    Task<ChatResult<ConversationPinResponse>> UnpinAsync(ChatCaller caller, int conversationId);
    Task<ChatResult<ApiSuccessDto>> UpdatePinOrderAsync(ChatCaller caller, UpdatePinnedConversationOrderDto dto);
    Task<ChatResult<ConversationMuteChange>> MuteAsync(ChatCaller caller, int conversationId, CancellationToken cancellationToken);
    Task<ChatResult<ConversationMuteChange>> UnmuteAsync(ChatCaller caller, int conversationId, CancellationToken cancellationToken);
}
