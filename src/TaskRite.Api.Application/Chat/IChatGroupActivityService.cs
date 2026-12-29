using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Group changes that are recorded in the conversation as a server-written activity message.</summary>
public interface IChatGroupActivityService
{
    Task<ChatResult<IGroupChangeResponse>> AddMemberAsync(ChatCaller caller, AddMemberDto dto);
    Task<ChatResult<IGroupChangeResponse>> RenameAsync(ChatCaller caller, UpdateGroupNameDto dto);
    /// <summary>An empty photo URL removes the photo.</summary>
    Task<ChatResult<IGroupChangeResponse>> ChangePhotoAsync(ChatCaller caller, UpdateGroupPhotoDto dto);
}
