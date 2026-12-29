using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketTaskConversionService
{
    Task<OperationResult<TicketTaskConversionResult>> ConvertAsync(int productId, int ticketId, ConvertTicketToTaskDto request, CancellationToken cancellationToken = default);
}

