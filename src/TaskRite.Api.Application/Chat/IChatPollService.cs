using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Application.Chat;

public interface IChatPollService
{
    Task<ChatResult<ChatPollResponse>> CreateAsync(ChatCaller caller, CreatePollDto dto);
    Task<ChatResult<ChatPollResponse>> GetAsync(ChatCaller caller, int pollId);
    Task<ChatResult<List<ChatPollSummary>>> GetGroupPollsAsync(ChatCaller caller, int groupId);
    Task<ChatResult<ActionResponseDto>> VoteAsync(ChatCaller caller, VotePollDto dto);
    Task<ChatResult<ActionResponseDto>> RemoveVoteAsync(ChatCaller caller, RemovePollVoteDto dto);
}
