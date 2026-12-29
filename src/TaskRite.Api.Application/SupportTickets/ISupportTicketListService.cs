using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketListService
{
    Task<OperationResult<SupportTicketListResult>> ListAsync(int productId, SupportTicketListRequest request, CancellationToken cancellationToken = default);
}

