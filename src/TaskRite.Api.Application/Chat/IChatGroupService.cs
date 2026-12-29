using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Creates conversations and manages groups, apart from the changes announced in the group itself.</summary>
public interface IChatGroupService
{
    /// <summary>Returns the existing conversation of the two people, or creates it.</summary>
    Task<ChatResult<CreateGroupWithUsersDto>> CreateDirectConversationAsync(ChatCaller caller, CreateDirectGroupDto dto);
    Task<ChatResult<CreateGroupResponseDto>> CreateGroupAsync(ChatCaller caller, CreateGroupDto dto);
    Task<ChatResult<SuccessResponseDto>> RemoveMemberAsync(ChatCaller caller, RemoveMemberDto dto);
    Task<ChatResult<GroupDescriptionResponse>> UpdateDescriptionAsync(ChatCaller caller, int groupId, UpdateGroupDescriptionDto? dto, CancellationToken cancellationToken);
    Task<ChatResult<GroupDeletedResponse>> DeleteGroupAsync(ChatCaller caller, int groupId, CancellationToken cancellationToken);
}
