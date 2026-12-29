using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Calendar;

public sealed class CalendarRealtimeNotifier : ICalendarRealtimeNotifier
{
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<CalendarRealtimeNotifier> _logger;

    public CalendarRealtimeNotifier(IRealtimeNotifier realtime, ILogger<CalendarRealtimeNotifier> logger)
    {
        _realtime = realtime;
        _logger = logger;
    }

    public async Task CalendarChangedAsync(int productId, int? eventId, string action, CancellationToken cancellationToken = default)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(productId)).SendAsync("CalendarChanged", new
            {
                ProductId = productId,
                EventId = eventId,
                Action = action
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Calendar realtime notification failed. ProductId={ProductId}, EventId={EventId}, Action={Action}", FailureCode.Of(ex), productId, eventId, action);
        }
    }
}
