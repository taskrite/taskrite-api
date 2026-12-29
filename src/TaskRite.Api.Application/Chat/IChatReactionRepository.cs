namespace TaskRite.Api.Application.Chat;

public interface IChatReactionRepository
{
    Task<IReadOnlyList<ChatReactionSummaryRow>> GetReactionSummariesAsync(
        IReadOnlyCollection<int> messageIds,
        int currentUserId,
        CancellationToken cancellationToken = default);

    Task<ChatReactionToggleResult> ToggleReactionAsync(
        int messageId,
        int userId,
        string emoji,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChatReactionDetailRow>> GetMessageReactionsAsync(
        int messageId,
        CancellationToken cancellationToken = default);
}

public sealed record ChatReactionSummaryRow(
    int MessageId,
    string Emoji,
    int UserId,
    string Username);

public sealed record ChatReactionToggleResult(
    bool WasAdded,
    int? GroupId);

public sealed record ChatReactionDetailRow(
    string Emoji,
    string Username,
    int UserId,
    DateTime CreatedAt);
