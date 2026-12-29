namespace TaskRite.Api.Application.Chat;

public interface IChatMutationRepository
{
    Task<DurableChatResult> CreateOrReplayMessageAsync(int groupId, int userId, string body, int? replyId, string key, CancellationToken cancellationToken = default)
        => throw new DurableChatException(503, "chat_durable_unavailable");
    Task<string?> GetGroupNameAsync(int groupId, CancellationToken cancellationToken = default);
    Task<int> InsertMessageAsync(int groupId, int userId, string message, int? replyToMessageId, CancellationToken cancellationToken = default);
    Task<int?> GetUserIdByUsernameAsync(string username, CancellationToken cancellationToken = default);
    Task InsertMentionAsync(int messageId, int userId, CancellationToken cancellationToken = default);
    Task<ChatConversationPinState?> GetPinStateAsync(int productId, int userId, int conversationId, CancellationToken cancellationToken = default);
    Task<int> CountActivePinsExcludingAsync(int productId, int userId, int conversationId, CancellationToken cancellationToken = default);
    Task<int> GetNextPinSortOrderAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task RevivePinAsync(int pinId, int sortOrder, int updatedBy, CancellationToken cancellationToken = default);
    Task InsertPinAsync(int productId, int userId, int conversationId, int sortOrder, CancellationToken cancellationToken = default);
    Task UnpinAsync(int conversationId, int userId, CancellationToken cancellationToken = default);
    Task UpdatePinnedOrderAsync(int productId, int userId, IReadOnlyList<int> conversationIdsInOrder, CancellationToken cancellationToken = default);
}

public sealed record ChatConversationPinState(int Id, bool IsDeleted, int SortOrder);
