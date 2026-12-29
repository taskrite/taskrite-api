using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messages.Models;

namespace TaskRite.Api.Application.Messages;

public interface IMessageService
{
    Task<OperationResult<IReadOnlyCollection<MessageDto>>> GetUserMessagesAsync(int userId, bool unreadOnly, int limit, CancellationToken cancellationToken = default);
    Task<OperationResult<MessageCountResponseDto>> GetUnreadCountAsync(int userId, CancellationToken cancellationToken = default);
    Task<OperationResult<MessageSuccessResponseDto>> MarkAsReadAsync(int messageId, CancellationToken cancellationToken = default);
    Task<OperationResult<MessageSuccessResponseDto>> MarkAllAsReadAsync(int userId, CancellationToken cancellationToken = default);
    Task<OperationResult<MessageSuccessResponseDto>> DeleteAsync(int messageId, CancellationToken cancellationToken = default);
}


