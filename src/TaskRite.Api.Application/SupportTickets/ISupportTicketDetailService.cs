using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketDetailService
{
    Task<OperationResult<SupportTicketDetailResult>> GetDetailAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
}

