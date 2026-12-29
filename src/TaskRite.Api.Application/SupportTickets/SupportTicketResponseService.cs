using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketResponseService : ISupportTicketResponseService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketResponseRepository _repository;
    private readonly ISupportTicketRealtimeNotifier? _realtimeNotifier;
    private readonly ILogger<SupportTicketResponseService>? _logger;
    private readonly ISupportTicketFollowerNotifier? _followers;

    public SupportTicketResponseService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketResponseRepository repository,
        ISupportTicketRealtimeNotifier? realtimeNotifier = null,
        ILogger<SupportTicketResponseService>? logger = null,
        ISupportTicketFollowerNotifier? followers = null)
    {
        _followers = followers;
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _realtimeNotifier = realtimeNotifier;
        _logger = logger;
    }

    public Task<bool> ReplyReceiptsAvailableAsync(CancellationToken cancellationToken = default)
        => _repository.ReplyReceiptSchemaAvailableAsync(cancellationToken);

    public async Task<OperationResult<AddTicketResponseResult>> AddAsync(int productId, int ticketId, AddTicketResponseRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<AddTicketResponseResult>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<AddTicketResponseResult>.Forbidden("You don't have access to this product");
        if (string.IsNullOrWhiteSpace(request.Content))
            return OperationResult<AddTicketResponseResult>.Validation("Response content is required");
        if (!await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken))
            return OperationResult<AddTicketResponseResult>.Forbidden();

        var content = request.Content.Trim();
        if (SupportTicketWritePolicy.HasLegacyMarker(content))
            return OperationResult<AddTicketResponseResult>.Validation("Reserved internal note marker is not allowed in public replies");
        var key = request.IdempotencyKey;
        // A comma means several header values were joined into one, so it never identifies a single reply.
        if (key != null && (!SupportTicketWritePolicy.IsValidIdempotencyKey(key) || key.Contains(',')))
            return OperationResult<AddTicketResponseResult>.Validation("Invalid Idempotency-Key");

        var userId = _currentUser.UserId;
        var actor = await _repository.GetActorContextAsync(productId, userId, cancellationToken);
        TicketReplyWrite write;
        try
        {
            write = key is null
                ? new(TicketReplyWriteStatus.Created, await _repository.AddResponseAsync(productId, ticketId, userId, content, actor, cancellationToken))
                : await _repository.AddResponseWithReceiptAsync(productId, ticketId, userId, content, actor, key, cancellationToken);
        }
        catch (SupportTicketReceiptUnavailableException)
        {
            return OperationResult<AddTicketResponseResult>.ServiceUnavailable("Support reply receipt schema is unavailable");
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<AddTicketResponseResult>.Forbidden();
        }

        var responseId = write.ResponseId;
        switch (write.Status)
        {
            case TicketReplyWriteStatus.Forbidden:
                return OperationResult<AddTicketResponseResult>.Forbidden();
            case TicketReplyWriteStatus.NotFound:
                return OperationResult<AddTicketResponseResult>.NotFound();
            case TicketReplyWriteStatus.Conflict:
                return OperationResult<AddTicketResponseResult>.Conflict("Idempotency-Key has already been used", "support_reply_key_conflict");
            case TicketReplyWriteStatus.Created:
                await PostCommitAsync("realtime", () => NotifyTicketChangedAsync(productId, ticketId, "response-added", CancellationToken.None));
                if (_followers != null)
                    await PostCommitAsync("followers", () => _followers.NotifyAsync(productId, ticketId, userId,
                        "New reply on a ticket you follow", $"A new reply was added to SUP-{ticketId}.", CancellationToken.None));
                break;
            case TicketReplyWriteStatus.Replayed:
                break;
            default:
                throw new InvalidOperationException("Unknown support reply write result.");
        }

        return OperationResult<AddTicketResponseResult>.Success(new AddTicketResponseResult
        {
            ResponseId = responseId,
            Content = content
        });
    }

    private async Task PostCommitAsync(string integration, Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Committed reply integration failed. Integration={Integration} FailureType={FailureType}", integration, ex.GetType().Name);
        }
    }

    public async Task<OperationResult> DeleteAsync(int productId, int ticketId, int responseId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden("You don't have access to this product");
        if (!await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden();

        var actor = await _repository.GetActorContextAsync(productId, _currentUser.UserId, cancellationToken);
        string? deletedContent;
        try
        {
            deletedContent = await _repository.DeleteResponseAsync(productId, ticketId, responseId, _currentUser.UserId, actor, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult.Forbidden();
        }

        if (deletedContent == null)
            return OperationResult.NotFound("Response not found");

        await NotifyTicketChangedAsync(productId, ticketId, "response-deleted", cancellationToken);
        return OperationResult.Success();
    }

    private Task NotifyTicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken)
    {
        return _realtimeNotifier?.TicketChangedAsync(productId, ticketId, action, cancellationToken) ?? Task.CompletedTask;
    }
}
