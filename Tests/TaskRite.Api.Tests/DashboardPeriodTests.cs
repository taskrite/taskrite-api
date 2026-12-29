using TaskRite.Api.Infrastructure.Dashboard;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DashboardPeriodTests
{
    // 2026-07-15 is a Wednesday.
    [Theory]
    [InlineData("week", "2026-07-15", "2026-07-13", "2026-07-16", "2026-06-08")]
    [InlineData("lastweek", "2026-07-15", "2026-07-06", "2026-07-13", "2026-06-01")]
    [InlineData("last7", "2026-07-15", "2026-07-09", "2026-07-16", "2026-06-08")]
    [InlineData("last30", "2026-07-15", "2026-06-16", "2026-07-16", "2026-06-08")]
    [InlineData("week", "2026-07-13", "2026-07-13", "2026-07-14", "2026-06-08")] // Monday starts its own week.
    [InlineData("week", "2026-07-19", "2026-07-13", "2026-07-20", "2026-06-08")] // Sunday still belongs to it.
    public void PeriodBoundariesFollowMondayBasedWeeks(string period, string today, string start, string rangeEnd, string teamWeeksStart)
    {
        var now = DateTime.Parse(today).AddHours(23);

        var resolved = DashboardPeriod.Resolve(period, now);

        Assert.Equal(DateTime.Parse(start), resolved.Start);
        Assert.Equal(DateTime.Parse(rangeEnd), resolved.RangeEnd);
        Assert.Equal(DateTime.Parse(teamWeeksStart), resolved.TeamWeeksStart);
        Assert.Equal(DateTime.Parse(today), resolved.Today);
        Assert.Equal(DateTime.Parse(today).AddDays(1), resolved.Tomorrow);
        Assert.Equal(resolved.TeamWeeksStart.AddDays(42), resolved.TeamWeeksEnd);
    }
}
