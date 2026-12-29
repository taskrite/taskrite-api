namespace TaskRite.Api.Infrastructure.Dashboard;

/// <summary>
/// The date boundaries of one dashboard request, all calendar days in the installation's time zone.
/// Snapshot metrics (open, overdue, due today) always use today; period metrics cover [Start, RangeEnd).
/// </summary>
internal sealed record DashboardPeriod(DateTime Now, DateTime Start, DateTime RangeEnd, DateTime TeamWeeksStart)
{
    /// <summary>How many weeks the team statistics show, the last one being the week the period ends in.</summary>
    internal const int TeamWeekCount = 6;

    internal DateTime Today => Now.Date;
    internal DateTime Tomorrow => Now.Date.AddDays(1);
    internal DateTime TeamWeeksEnd => TeamWeeksStart.AddDays(7 * TeamWeekCount);

    internal static DashboardPeriod Resolve(string period, DateTime now)
    {
        var tomorrow = now.Date.AddDays(1);
        var weekStart = MondayOf(now.Date);
        var rangeEnd = period == "lastweek" ? weekStart : tomorrow;
        var start = period switch
        {
            "last7" => tomorrow.AddDays(-7),
            "last30" => tomorrow.AddDays(-30),
            "lastweek" => weekStart.AddDays(-7),
            _ => weekStart
        };
        var teamWeeksStart = MondayOf(rangeEnd.AddDays(-1)).AddDays(-7 * (TeamWeekCount - 1));
        return new(now, start, rangeEnd, teamWeeksStart);
    }

    private static DateTime MondayOf(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));
}
