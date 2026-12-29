using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketCreateService
{
    Task<OperationResult<CreateSupportTicketResult>> CreateAsync(int productId, CreateSupportTicketRequest request, CancellationToken cancellationToken = default);
}

