using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketUserDepartmentService
{
    Task<OperationResult<SupportTicketUserDepartmentResult>> GetUserDepartmentAsync(int productId, CancellationToken cancellationToken = default);
}

