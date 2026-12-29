namespace TaskRite.Api.Application.Chat;

public interface IChatQueryRepository
{
    Task<IReadOnlyList<ChatConversationListRow>> GetConversationsForUserAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatConversationListRow>> GetPinnedConversationsForUserAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<int> MarkGroupMessagesReadAsync(int groupId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatGroupMemberRow>> GetGroupMembersAsync(int groupId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<int, IReadOnlyList<ChatGroupMemberRow>>> GetMembersForGroupsAsync(IReadOnlyCollection<int> groupIds, CancellationToken cancellationToken = default);
    Task<ChatSharedItemsProjection> GetConversationSharedItemsAsync(int groupId, CancellationToken cancellationToken = default);
}

public sealed record ChatConversationListRow(
    int Id,
    string Name,
    int ProductId,
    int CreatedBy,
    DateTime CreatedAt,
    bool IsGroup,
    string? LastMessage,
    DateTime? LastMessageSentAt,
    string? LastMessageUsername,
    int UnreadCount,
    bool IsPinned,
    int? PinOrder,
    bool HasMention,
    int MemberCount,
    string? PhotoUrl);

public sealed record ChatGroupMemberRow(
    int GroupId,
    int UserId,
    string Username,
    DateTime JoinedAt,
    string? Name,
    string? Surname,
    string? AvatarUrl);

public sealed record ChatSharedItemsProjection(
    IReadOnlyList<ChatSharedTaskRow> Tasks,
    IReadOnlyList<ChatSharedTicketRow> Tickets);

public sealed record ChatSharedTaskRow(
    int TaskId,
    int? TaskOwner,
    string Title,
    string Priority,
    DateTime? DueDate,
    string StatusText,
    string AssignedTo,
    string StatusColumn,
    DateTime SharedAt,
    string? SharedByUsername,
    string? SharedByName,
    int SharedMessageId);

public sealed record ChatSharedTicketRow(
    int Id,
    string Title,
    string Description,
    string Status,
    string Priority,
    string FromDepartment,
    string ToDepartment,
    string CreatedBy,
    string AssignedTo,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    DateTime SharedAt,
    string? SharedByUsername,
    string? SharedByName,
    int SharedMessageId);
