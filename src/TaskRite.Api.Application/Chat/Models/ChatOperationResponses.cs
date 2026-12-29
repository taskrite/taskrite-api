using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Chat.Models;

public sealed record ConversationReadResponse(int GroupId, int InsertedRows);

/// <summary><paramref name="SortOrder"/> is left out of the response to an unpin.</summary>
public sealed record ConversationPinResponse(
    bool Success,
    bool IsPinned,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SortOrder = null);

/// <summary>Also sent to the person's other tabs as ConversationMuteChanged.</summary>
public sealed record ConversationMuteChange(int ConversationId, bool IsMuted);

public sealed record GroupDescriptionResponse(int Id, string? Description);

public sealed record GroupDeletedResponse(int Id, bool Deleted);

/// <summary>Answers of the group change endpoints; each case has its own set of fields.</summary>
public interface IGroupChangeResponse;

public sealed record GroupMemberUnchangedResponse(int Id, bool Changed = false) : IGroupChangeResponse;

public sealed record GroupNameUnchangedResponse(int Id, string Name, bool Changed = false) : IGroupChangeResponse;

public sealed record GroupPhotoUnchangedResponse(int Id, string? PhotoUrl, bool Changed = false) : IGroupChangeResponse;

public sealed record GroupChangedResponse(int Id, string? Name, string? PhotoUrl, bool Changed = true) : IGroupChangeResponse;

/// <summary>A page of history, oldest message first.</summary>
public sealed record ChatMessagePage(
    List<ChatMessageResponseDto> Items,
    bool HasMore,
    int? OldestMessageId,
    int? NewestMessageId,
    int PageSize);

/// <summary>An edit or a deletion; also sent to the conversation as MessageUpdated.</summary>
public sealed record ChatMessageChange(string Id, int GroupId, string? Message, DateTime? EditedAt, DateTime? DeletedAt);

/// <summary>Also sent to the conversation as PinnedMessagesChanged.</summary>
public sealed record MessagePinChange(int GroupId, string MessageId, bool Pinned, int ByUserId);

public sealed record PinnedMessageResponse(
    string MessageId,
    int GroupId,
    string? Message,
    int UserId,
    string Username,
    string? Name,
    string? Surname,
    DateTime SentAt,
    int PinnedBy,
    string PinnedByName,
    DateTime PinnedAt);

public sealed record MessageReactionGroup(string Emoji, int Count, List<MessageReactionUser> Users);

public sealed record MessageReactionUser(string Username, int UserId, DateTime CreatedAt);

/// <summary>Also sent to the conversation as PollCreated.</summary>
public sealed record ChatPollResponse(
    int Id,
    int GroupId,
    string Question,
    string CreatedBy,
    int CreatedByUserId,
    DateTime CreatedAt,
    DateTime? ExpiresAt,
    List<ChatPollOptionResponse> Options,
    int TotalVotes);

/// <summary>Id and text appear under two names because clients read both.</summary>
public sealed record ChatPollOptionResponse(
    int Id,
    int OptionId,
    string Text,
    string OptionText,
    int DisplayOrder,
    int VoteCount,
    bool HasUserVoted);

public sealed record ChatSearchResponse(int Total, ChatSearchCounts Counts, IReadOnlyList<ChatSearchResult> Results)
{
    public static readonly ChatSearchResponse Empty = new(0, new(0, 0, 0), []);
}

public sealed record ChatSearchCounts(int Messages, int Files, int Tasks);

public sealed record ChatSearchResult(
    string Id,
    int GroupId,
    string GroupName,
    bool IsGroup,
    int UserId,
    string Username,
    string? Name,
    string? Surname,
    string? AvatarUrl,
    string? Message,
    DateTime SentAt,
    int? ReplyToMessageId,
    string Kind);
