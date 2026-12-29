using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketLifecycleService : ISupportTicketLifecycleService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketLifecycleRepository _repository;
    private readonly ISupportTicketRealtimeNotifier? _realtimeNotifier;

    public SupportTicketLifecycleService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketLifecycleRepository repository,
        ISupportTicketRealtimeNotifier? realtimeNotifier = null)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _realtimeNotifier = realtimeNotifier;
    }

    public async Task<OperationResult> DeleteAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden("You don't have access to this product");
        if (!await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden();

        var actor = await _repository.GetActorContextAsync(productId, _currentUser.UserId, cancellationToken);
        var deleted = await _repository.DeleteTicketAsync(productId, ticketId, _currentUser.UserId, actor, cancellationToken);
        if (!deleted)
        {
            // The write re-checks access; tell a revoked actor apart from a ticket that is already gone.
            return await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken)
                ? OperationResult.NotFound("Ticket not found")
                : OperationResult.Forbidden();
        }

        await NotifyTicketChangedAsync(productId, ticketId, "deleted", cancellationToken);
        return OperationResult.Success();
    }

    private Task NotifyTicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken)
    {
        return _realtimeNotifier?.TicketChangedAsync(productId, ticketId, action, cancellationToken) ?? Task.CompletedTask;
    }
}

