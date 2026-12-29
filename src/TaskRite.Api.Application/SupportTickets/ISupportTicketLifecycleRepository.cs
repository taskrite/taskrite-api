using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketLifecycleRepository
{
    Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> DeleteTicketAsync(int productId, int ticketId, int userId, TicketActorContext actor, CancellationToken cancellationToken = default);
}

