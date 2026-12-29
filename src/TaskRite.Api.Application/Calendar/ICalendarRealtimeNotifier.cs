namespace TaskRite.Api.Application.Calendar;

public interface ICalendarRealtimeNotifier
{
    Task CalendarChangedAsync(int productId, int? eventId, string action, CancellationToken cancellationToken = default);
}
