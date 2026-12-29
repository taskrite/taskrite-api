using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatPollService(
    IRealtimeNotifier realtime,
    IWorkItemAccessService workItemAccess,
    IChatPollRepository polls) : IChatPollService
{
    private const int MinOptions = 2;
    private const string InvalidPoll = "Invalid poll data. At least 2 options are required.";
    private const string InvalidData = "Invalid data.";

    public async Task<ChatResult<ChatPollResponse>> CreateAsync(ChatCaller caller, CreatePollDto dto)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (dto == null || dto.GroupId <= 0)
            return ChatError.Invalid(InvalidPoll);
        if (!await workItemAccess.CanAccessChatGroupAsync(dto.GroupId, caller.UserId))
            return ChatError.Forbidden;

        var options = (dto.Options ?? [])
            .Where(option => !string.IsNullOrWhiteSpace(option))
            .Select(option => option.Trim())
            .ToList();
        if (string.IsNullOrWhiteSpace(dto.Question) || options.Count < MinOptions)
            return ChatError.Invalid(InvalidPoll);
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        var poll = await polls.CreatePollAsync(dto.GroupId, caller.UserId, dto.Question.Trim(), options, TurkeyTime.ToWallTime(dto.ExpiresAt));
        var response = ToResponse(poll, caller.Username);
        await realtime.Conversation(dto.GroupId).SendAsync("PollCreated", response);
        return response;
    }

    public async Task<ChatResult<ChatPollResponse>> GetAsync(ChatCaller caller, int pollId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        var groupId = await polls.GetPollGroupIdAsync(pollId);
        if (!groupId.HasValue)
            return ChatError.NotFound();
        if (!await workItemAccess.CanAccessChatGroupAsync(groupId.Value, caller.UserId))
            return ChatError.Forbidden;

        var poll = await polls.GetPollAsync(pollId, caller.UserId);
        return poll == null ? ChatError.NotFound() : ToResponse(poll, poll.CreatedByUsername);
    }

    public async Task<ChatResult<List<ChatPollSummary>>> GetGroupPollsAsync(ChatCaller caller, int groupId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(groupId, caller.UserId))
            return ChatError.Forbidden;
        return (await polls.GetGroupPollsAsync(groupId)).ToList();
    }

    public async Task<ChatResult<ActionResponseDto>> VoteAsync(ChatCaller caller, VotePollDto dto)
    {
        if (dto == null || dto.PollId <= 0 || dto.OptionId <= 0)
            return ChatError.Invalid(InvalidData);
        if (await CheckVoterAsync(caller, dto.PollId) is { } error)
            return error;

        var vote = await polls.AddVoteAsync(dto.PollId, dto.OptionId, caller.UserId);
        if (!vote.Success)
            return ChatError.Invalid(DescribeVoteError(vote.Error));

        var percentage = vote.TotalVotes > 0 ? Math.Round((double)vote.VoteCount / vote.TotalVotes * 100, 1) : 0;
        await realtime.Conversation(vote.GroupId).SendAsync("PollVoted", new
        {
            pollId = dto.PollId,
            optionId = dto.OptionId,
            username = caller.Username,
            voteCount = vote.VoteCount,
            percentage
        });
        return new ActionResponseDto { Success = true, Action = "voted" };
    }

    public async Task<ChatResult<ActionResponseDto>> RemoveVoteAsync(ChatCaller caller, RemovePollVoteDto dto)
    {
        if (dto == null || dto.PollId <= 0)
            return ChatError.Invalid(InvalidData);
        if (await CheckVoterAsync(caller, dto.PollId) is { } error)
            return error;

        var removed = await polls.RemoveVoteAsync(dto.PollId, caller.UserId);
        if (removed == null)
            return ChatError.Invalid("No vote to remove was found.");

        await realtime.Conversation(removed.GroupId).SendAsync("PollVoteRemoved", new
        {
            pollId = dto.PollId,
            optionId = removed.OptionId,
            username = caller.Username,
            voteCount = removed.VoteCount
        });
        return new ActionResponseDto { Success = true, Action = "removed" };
    }

    private static string DescribeVoteError(string? error) => error switch
    {
        ChatPollVoteErrors.DuplicateVote => "You have already voted in this poll. Remove your previous vote first.",
        ChatPollVoteErrors.PollExpired => "The poll has expired.",
        _ => "Invalid poll option."
    };

    private async Task<ChatError?> CheckVoterAsync(ChatCaller caller, int pollId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        var groupId = await polls.GetPollGroupIdAsync(pollId);
        if (!groupId.HasValue)
            return ChatError.NotFound("Poll not found.");
        if (!await workItemAccess.CanAccessChatGroupAsync(groupId.Value, caller.UserId))
            return ChatError.Forbidden;
        return string.IsNullOrEmpty(caller.Username) ? ChatError.Unauthorized : null;
    }

    private static ChatPollResponse ToResponse(ChatPollProjection poll, string createdBy) => new(
        poll.Id,
        poll.GroupId,
        poll.Question,
        createdBy,
        poll.CreatedBy,
        poll.CreatedAt,
        poll.ExpiresAt,
        poll.Options.Select(option => new ChatPollOptionResponse(
            option.Id,
            option.Id,
            option.OptionText,
            option.OptionText,
            option.DisplayOrder,
            option.VoteCount,
            option.HasUserVoted)).ToList(),
        poll.TotalVotes);
}
