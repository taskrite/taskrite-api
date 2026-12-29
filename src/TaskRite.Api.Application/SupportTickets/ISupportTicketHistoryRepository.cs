using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketHistoryRepository
{
    Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<TicketHistoryItemDto>> GetHistoryAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
}

