using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Reads the conversations a person belongs to, their members and what was shared in them.</summary>
public interface IChatConversationService
{
    Task<ChatResult<List<UserListItemDto>>> GetProductUsersAsync(ChatCaller caller, int productId);
    Task<ChatResult<List<GroupListItemDto>>> GetConversationsAsync(ChatCaller caller, int productId, CancellationToken cancellationToken);
    Task<ChatResult<List<GroupListItemDto>>> GetPinnedConversationsAsync(ChatCaller caller, int productId, CancellationToken cancellationToken);
    Task<ChatResult<ConversationSharedItemsDto>> GetSharedItemsAsync(ChatCaller caller, int groupId, CancellationToken cancellationToken);
    /// <summary>Opening the member list also marks the conversation as read.</summary>
    Task<ChatResult<List<MemberListItemDto>>> GetMembersAsync(ChatCaller caller, int groupId, CancellationToken cancellationToken);
    Task<ChatResult<ConversationReadResponse>> MarkAsReadAsync(ChatCaller caller, int groupId);
}
