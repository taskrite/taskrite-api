using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketListRepository
{
    Task<IReadOnlyCollection<int>> GetUserDepartmentsAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<SupportTicketListResult> ListAsync(int productId, SupportTicketListQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, SupportTicketSlaPolicy>> GetSlaPoliciesAsync(int productId, CancellationToken cancellationToken = default);
}

