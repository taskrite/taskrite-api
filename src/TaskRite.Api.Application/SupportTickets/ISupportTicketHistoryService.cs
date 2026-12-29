using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketHistoryService
{
    Task<OperationResult<IReadOnlyCollection<TicketHistoryItemDto>>> GetHistoryAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
}

