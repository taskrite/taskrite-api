using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketUpdateService
{
    Task<OperationResult<SupportTicketUpdateResult>> UpdateAsync(int productId, int ticketId, UpdateSupportTicketRequest request, CancellationToken cancellationToken = default);
}

