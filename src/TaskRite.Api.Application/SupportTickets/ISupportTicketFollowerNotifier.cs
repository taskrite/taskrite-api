namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketFollowerNotifier
{
    /// <summary>Notifies current followers (who can still read the ticket) except the actor and the requester.</summary>
    Task NotifyAsync(int productId, int ticketId, int actorUserId, string title, string content, CancellationToken cancellationToken = default);
}
