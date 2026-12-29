using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketUserDepartmentRepository
{
    Task<SupportTicketUserDepartmentResult> GetUserDepartmentAsync(int productId, int userId, CancellationToken cancellationToken = default);
}

