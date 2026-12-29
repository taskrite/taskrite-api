using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketUpdateRepository
{
    Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    Task<bool> CanAssignTicketAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<SupportTicketUpdateState?> GetStateAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<bool> IsUserInProductAsync(int productId, int targetUserId, CancellationToken cancellationToken = default);
    Task<bool> IsUserInDepartmentForProductAsync(int productId, int targetUserId, int departmentId, CancellationToken cancellationToken = default);
    Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<SupportTicketUpdateResult?> UpdateAsync(int productId, int ticketId, int userId, UpdateSupportTicketRequest request, SupportTicketUpdateState state, TicketActorContext actor, CancellationToken cancellationToken = default);
}
