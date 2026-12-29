using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketLifecycleService
{
    Task<OperationResult> DeleteAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
}

