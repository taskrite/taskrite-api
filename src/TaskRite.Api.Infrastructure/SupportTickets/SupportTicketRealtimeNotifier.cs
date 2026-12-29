using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketRealtimeNotifier : ISupportTicketRealtimeNotifier
{
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<SupportTicketRealtimeNotifier> _logger;

    public SupportTicketRealtimeNotifier(IRealtimeNotifier realtime, ILogger<SupportTicketRealtimeNotifier> logger)
    {
        _realtime = realtime;
        _logger = logger;
    }

    public async Task TicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken = default)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(productId)).SendAsync("SupportTicketChanged", new
            {
                // Product groups receive only an opaque scope invalidation. Ticket access is rechecked over HTTP.
                ProductId = productId
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Support ticket realtime notification failed. ProductId={ProductId}, TicketId={TicketId}, Action={Action}", FailureCode.Of(ex), productId, ticketId, action);
        }
    }
}
