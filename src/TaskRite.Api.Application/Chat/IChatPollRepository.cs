namespace TaskRite.Api.Application.Chat;

public interface IChatPollRepository
{
    Task<ChatPollProjection> CreatePollAsync(int groupId, int createdBy, string question, IReadOnlyList<string> options, DateTime? expiresAt = null, CancellationToken cancellationToken = default);
    Task<int?> GetPollGroupIdAsync(int pollId, CancellationToken cancellationToken = default);
    Task<ChatPollProjection?> GetPollAsync(int pollId, int currentUserId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatPollSummary>> GetGroupPollsAsync(int groupId, CancellationToken cancellationToken = default);
    Task<ChatPollVoteResult> AddVoteAsync(int pollId, int optionId, int userId, CancellationToken cancellationToken = default);
    Task<ChatPollVoteRemovalResult?> RemoveVoteAsync(int pollId, int userId, CancellationToken cancellationToken = default);
}

public sealed record ChatPollProjection(
    int Id,
    int GroupId,
    string Question,
    int CreatedBy,
    string CreatedByUsername,
    DateTime CreatedAt,
    DateTime? ExpiresAt,
    IReadOnlyList<ChatPollOptionProjection> Options,
    int TotalVotes);

public sealed record ChatPollOptionProjection(
    int Id,
    string OptionText,
    int DisplayOrder,
    int VoteCount,
    bool HasUserVoted);

public sealed record ChatPollSummary(
    int Id,
    string Question,
    string CreatedBy,
    DateTime CreatedAt,
    int TotalVotes);

/// <summary>Values of <see cref="ChatPollVoteResult.Error"/>.</summary>
public static class ChatPollVoteErrors
{
    public const string PollNotFound = "PollNotFound";
    public const string PollExpired = "PollExpired";
    public const string OptionDoesNotBelongToPoll = "OptionDoesNotBelongToPoll";
    public const string DuplicateVote = "DuplicateVote";
}

public sealed record ChatPollVoteResult(
    int PollId,
    int GroupId,
    int OptionId,
    int VoteCount,
    int TotalVotes,
    bool Success,
    string? Error);

public sealed record ChatPollVoteRemovalResult(
    int PollId,
    int GroupId,
    int OptionId,
    int VoteCount);
