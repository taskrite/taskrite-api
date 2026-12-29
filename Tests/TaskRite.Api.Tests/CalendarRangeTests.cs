using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CalendarRangeTests
{
    private static readonly InstallationTimeZone Istanbul = InstallationTimeZone.Find("Europe/Istanbul")!;

    [Fact]
    public void The_last_day_counts_in_full()
    {
        var range = CalendarRange.Of(new() { StartDate = new(2026, 11, 2), EndDate = new(2026, 11, 8) }, Istanbul);

        Assert.Equal(new DateTime(2026, 11, 2), range.Start);
        Assert.Equal(new DateTime(2026, 11, 9), range.EndExclusive);
    }

    [Fact]
    public void The_instants_the_web_client_sends_mean_the_same_days_in_Turkey()
    {
        // 2 November 00:00 to 8 November 23:59:59.999 in Turkey, written in UTC.
        var range = CalendarRange.Of(new()
        {
            StartDate = new DateTime(2026, 11, 1, 21, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2026, 11, 8, 20, 59, 59, 999, DateTimeKind.Utc)
        }, Istanbul);

        Assert.Equal(new DateTime(2026, 11, 2), range.Start);
        Assert.Equal(new DateTime(2026, 11, 9), range.EndExclusive);
    }

    [Fact]
    public void The_viewers_time_zone_decides_when_the_days_begin()
    {
        // 2 November 00:00 to 23:59 in New York, written in UTC.
        var range = CalendarRange.Of(new()
        {
            StartDate = new DateTime(2026, 11, 2, 5, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2026, 11, 3, 4, 59, 0, DateTimeKind.Utc),
            TimeZone = "America/New_York"
        }, Istanbul);

        Assert.Equal((new DateTime(2026, 11, 2), new DateTime(2026, 11, 3)), (range.Start, range.EndExclusive));
        // The same moments on the clock the database uses, UTC+03:00.
        Assert.Equal((new DateTime(2026, 11, 2, 8, 0, 0), new DateTime(2026, 11, 3, 8, 0, 0)), (range.StartAt, range.EndAt));
    }
}
