using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketInsightRepository
{
    Task<bool> CanReadTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    /// <summary>Null when the viewer cannot read the ticket.</summary>
    Task<RequesterHistory?> GetRequesterHistoryAsync(int productId, int ticketId, int viewerId, int limit, CancellationToken cancellationToken = default);
    /// <summary>Null when the followers table is missing.</summary>
    Task<IReadOnlyList<TicketFollower>?> GetFollowersAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    /// <summary>False when the followers table is missing.</summary>
    Task<bool> SetFollowingAsync(int productId, int ticketId, int userId, bool following, CancellationToken cancellationToken = default);
}
