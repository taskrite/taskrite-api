using TaskRite.Api.Application.Messages.Models;

namespace TaskRite.Api.Application.Messages;

public interface IMessageRepository
{
    Task<bool> MessageBelongsToUserAsync(int messageId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<MessageDto>> GetUserMessagesAsync(int userId, bool unreadOnly, int limit, CancellationToken cancellationToken = default);
    Task<int> GetUnreadCountAsync(int userId, CancellationToken cancellationToken = default);
    Task<bool> MarkAsReadAsync(int messageId, CancellationToken cancellationToken = default);
    Task<int> MarkAllAsReadAsync(int userId, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(int messageId, CancellationToken cancellationToken = default);
}

