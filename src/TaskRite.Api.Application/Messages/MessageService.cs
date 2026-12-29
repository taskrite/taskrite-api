using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messages.Models;

namespace TaskRite.Api.Application.Messages;

public sealed class MessageService : IMessageService
{
    private const string OwnMessagesOnlyMessage = "You can only view your own notifications";

    private readonly ICurrentUserService _currentUser;
    private readonly IMessageRepository _repository;

    public MessageService(ICurrentUserService currentUser, IMessageRepository repository)
    {
        _currentUser = currentUser;
        _repository = repository;
    }

    public async Task<OperationResult<IReadOnlyCollection<MessageDto>>> GetUserMessagesAsync(int userId, bool unreadOnly, int limit, CancellationToken cancellationToken = default)
    {
        var access = ValidateCurrentUser(userId);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<MessageDto>>();

        var safeLimit = Math.Clamp(limit, 1, 200);
        var messages = await _repository.GetUserMessagesAsync(userId, unreadOnly, safeLimit, cancellationToken);
        return OperationResult<IReadOnlyCollection<MessageDto>>.Success(messages);
    }

    public async Task<OperationResult<MessageCountResponseDto>> GetUnreadCountAsync(int userId, CancellationToken cancellationToken = default)
    {
        var access = ValidateCurrentUser(userId);
        if (!access.Succeeded)
            return access.ToFailure<MessageCountResponseDto>();

        return OperationResult<MessageCountResponseDto>.Success(new MessageCountResponseDto
        {
            Count = await _repository.GetUnreadCountAsync(userId, cancellationToken)
        });
    }

    public async Task<OperationResult<MessageSuccessResponseDto>> MarkAsReadAsync(int messageId, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<MessageSuccessResponseDto>();
        if (!await _repository.MessageBelongsToUserAsync(messageId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult<MessageSuccessResponseDto>.Forbidden();
        }

        var updated = await _repository.MarkAsReadAsync(messageId, cancellationToken);
        if (!updated)
        {
            return OperationResult<MessageSuccessResponseDto>.NotFound("Message not found");
        }

        return OperationResult<MessageSuccessResponseDto>.Success(new MessageSuccessResponseDto
        {
            Message = "Message marked as read",
            Success = true
        });
    }

    public async Task<OperationResult<MessageSuccessResponseDto>> MarkAllAsReadAsync(int userId, CancellationToken cancellationToken = default)
    {
        var access = ValidateCurrentUser(userId);
        if (!access.Succeeded)
            return access.ToFailure<MessageSuccessResponseDto>();

        var rowsAffected = await _repository.MarkAllAsReadAsync(userId, cancellationToken);
        return OperationResult<MessageSuccessResponseDto>.Success(new MessageSuccessResponseDto
        {
            Message = $"{rowsAffected} messages marked as read",
            Success = true
        });
    }

    public async Task<OperationResult<MessageSuccessResponseDto>> DeleteAsync(int messageId, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<MessageSuccessResponseDto>();
        if (!await _repository.MessageBelongsToUserAsync(messageId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult<MessageSuccessResponseDto>.Forbidden();
        }

        var deleted = await _repository.DeleteAsync(messageId, cancellationToken);
        if (!deleted)
        {
            return OperationResult<MessageSuccessResponseDto>.NotFound("Message not found");
        }

        return OperationResult<MessageSuccessResponseDto>.Success(new MessageSuccessResponseDto
        {
            Message = "Message deleted successfully",
            Success = true
        });
    }

    private OperationResult ValidateCurrentUser(int requestedUserId)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth;

        return _currentUser.UserId == requestedUserId
            ? OperationResult.Success()
            : OperationResult.Unauthorized(OwnMessagesOnlyMessage);
    }

    private OperationResult ValidateAuthenticated()
    {
        return _currentUser.IsAuthenticated
            ? OperationResult.Success()
            : OperationResult.Unauthorized("Invalid token.");
    }
}
