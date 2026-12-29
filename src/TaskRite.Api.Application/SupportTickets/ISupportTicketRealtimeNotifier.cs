namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketRealtimeNotifier
{
    Task TicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken = default);
}
