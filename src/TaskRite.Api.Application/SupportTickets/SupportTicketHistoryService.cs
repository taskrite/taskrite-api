using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketHistoryService : ISupportTicketHistoryService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketHistoryRepository _repository;

    public SupportTicketHistoryService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketHistoryRepository repository)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
    }

    public async Task<OperationResult<IReadOnlyCollection<TicketHistoryItemDto>>> GetHistoryAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<TicketHistoryItemDto>>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<IReadOnlyCollection<TicketHistoryItemDto>>.Forbidden("You don't have access to this product");
        if (!await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken))
            return OperationResult<IReadOnlyCollection<TicketHistoryItemDto>>.Forbidden();

        var history = await _repository.GetHistoryAsync(productId, ticketId, cancellationToken);
        return OperationResult<IReadOnlyCollection<TicketHistoryItemDto>>.Success(history.Where(item => !IsInternalNote(item)).ToList());
    }

    private static bool IsInternalNote(TicketHistoryItemDto item) =>
        SupportTicketWritePolicy.HasLegacyMarker(item.notes)
        || SupportTicketWritePolicy.HasLegacyMarker(item.oldValue)
        || SupportTicketWritePolicy.HasLegacyMarker(item.newValue);
}

