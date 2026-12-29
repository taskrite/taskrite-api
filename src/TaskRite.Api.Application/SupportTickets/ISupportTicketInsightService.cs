using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketInsightService
{
    Task<OperationResult<RequesterHistory>> GetRequesterHistoryAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<OperationResult<TicketFollowers>> GetFollowersAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<OperationResult<TicketFollowers>> SetFollowingAsync(int productId, int ticketId, bool following, CancellationToken cancellationToken = default);
}
