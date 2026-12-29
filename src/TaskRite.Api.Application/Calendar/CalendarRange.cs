using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Calendar;

/// <summary>
/// The period a calendar query covers. Due dates and all-day events are compared with its days, events with a time
/// with the moments those days begin and end in the viewer's time zone.
/// </summary>
/// <param name="Start">The first day.</param>
/// <param name="EndExclusive">The day after the last one, which counts in full.</param>
/// <param name="StartAt">The moment the period starts, as the database stores it.</param>
/// <param name="EndAt">The moment the period ends, as the database stores it.</param>
public readonly record struct CalendarRange(DateTime Start, DateTime EndExclusive, DateTime StartAt, DateTime EndAt)
{
    private const int DefaultDaysBefore = 7;
    private const int DefaultDaysAfter = 35;

    /// <summary>Without dates: last week and the next five weeks. Without a time zone: the installation's.</summary>
    public static CalendarRange Of(CalendarFilterDto filter, InstallationTimeZone installation)
    {
        var viewer = string.IsNullOrWhiteSpace(filter.TimeZone) ? installation : InstallationTimeZone.Find(filter.TimeZone) ?? installation;
        var today = viewer.Now.Date;
        var start = filter.StartDate is { } from ? viewer.ToWallTime(from) : today.AddDays(-DefaultDaysBefore);
        var end = (filter.EndDate is { } to ? viewer.ToWallTime(to).Date : today.AddDays(DefaultDaysAfter)).AddDays(1);
        return new(start, end, viewer.ToStored(start), viewer.ToStored(end));
    }
}
