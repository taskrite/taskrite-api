using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

/// <summary>Effective rights of the signed-in user on one interactive support ticket.</summary>
public interface IInteractiveTicketPermissionsService
{
    /// <returns>NotFound when the ticket is not in the product, Forbidden when the user cannot read it.</returns>
    Task<OperationResult<InteractiveTicketPermissionsDto>> GetAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
}
