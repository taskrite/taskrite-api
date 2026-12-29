using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketResponseService
{
    Task<OperationResult<AddTicketResponseResult>> AddAsync(int productId, int ticketId, AddTicketResponseRequest request, CancellationToken cancellationToken = default);
    /// <summary>Reply idempotency may be advertised only when it is both enabled and backed by the installed schema.</summary>
    Task<bool> ReplyReceiptsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<OperationResult> DeleteAsync(int productId, int ticketId, int responseId, CancellationToken cancellationToken = default);
}

