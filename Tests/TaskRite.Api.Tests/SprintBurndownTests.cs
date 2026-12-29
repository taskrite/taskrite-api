using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SprintBurndownTests
{
    private static readonly DateTime Start = new(2026, 11, 2);
    private static readonly InstallationTimeZone Istanbul = InstallationTimeZone.Find("Europe/Istanbul")!;

    [Fact]
    public void Todays_point_gets_live_totals_and_keeps_stored_scope_changes()
    {
        var today = Start.AddDays(1);
        var result = SprintBurndown.WithLiveToday(
            [new() { SnapshotDate = today, RemainingStoryPoints = 9, AddedStoryPoints = 3, RemovedTasks = 1 }, new() { SnapshotDate = Start, RemainingStoryPoints = 10 }],
            today, (4, 6));

        Assert.Equal([Start, today], result.Select(point => point.SnapshotDate));
        Assert.Equal((4, 6, 3, 1), (result[1].RemainingStoryPoints, result[1].CompletedStoryPoints, result[1].AddedStoryPoints, result[1].RemovedTasks));
        Assert.Equal(10, result[0].RemainingStoryPoints);
    }

    [Theory]
    [InlineData(4, 13, null, 3)]    // running: up to today
    [InlineData(20, 5, null, 4)]    // overdue: up to the planned end
    [InlineData(20, 13, 3, 2)]      // closed early: up to the closing day
    [InlineData(-1, 13, null, 0)]   // not started
    public void Missing_days_stop_at_the_earliest_end(int todayOffset, int endOffset, int? closedOffset, int missing)
    {
        SprintDailyPoint[] daily = [new() { SnapshotDate = Start }, new() { SnapshotDate = Start.AddDays(1) }];
        DateTime? closed = closedOffset is { } days ? Start.AddDays(days).AddHours(9) : null;
        Assert.Equal(missing, SprintBurndown.CountMissingDays(daily, Start, Start.AddDays(endOffset), closed, Start.AddDays(todayOffset), Istanbul));
    }

    [Fact]
    public void Closing_day_is_the_installations_day()
    {
        // 21:30 UTC is already the next day in Turkey.
        var closed = Start.AddDays(1).AddHours(21.5);
        Assert.Equal(3, SprintBurndown.CountMissingDays([], Start, null, closed, Start.AddDays(9), Istanbul));
        Assert.Equal(2, SprintBurndown.CountMissingDays([], Start, null, closed, Start.AddDays(9), InstallationTimeZone.Utc));
        Assert.Equal(0, SprintBurndown.CountMissingDays([], null, null, null, Start, Istanbul));
    }
}
