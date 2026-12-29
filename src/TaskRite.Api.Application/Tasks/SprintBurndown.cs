using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

/// <summary>Calendar rules of the sprint burndown. All dates are calendar days in the installation's time zone.</summary>
public static class SprintBurndown
{
    /// <summary>
    /// Replaces (or adds) today's point with the live totals. Scope changes keep the stored values because they come
    /// from the scope event log.
    /// </summary>
    public static SprintDailyPoint[] WithLiveToday(SprintDailyPoint[] daily, DateTime today, (long Remaining, long Done) live)
    {
        var stored = daily.FirstOrDefault(point => point.SnapshotDate.Date == today);
        var livePoint = new SprintDailyPoint
        {
            SnapshotDate = today,
            ObservedAtUtc = DateTime.UtcNow,
            RemainingStoryPoints = live.Remaining,
            CompletedStoryPoints = live.Done,
            AddedStoryPoints = stored?.AddedStoryPoints ?? 0,
            RemovedStoryPoints = stored?.RemovedStoryPoints ?? 0,
            AddedTasks = stored?.AddedTasks ?? 0,
            RemovedTasks = stored?.RemovedTasks ?? 0,
        };
        return daily
            .Where(point => point.SnapshotDate.Date != today)
            .Append(livePoint)
            .OrderBy(point => point.SnapshotDate)
            .ToArray();
    }

    /// <summary>
    /// Days without a stored point, from the start date up to the earliest of today, the planned end and the day the
    /// sprint was closed. Zero when the sprint has no start date or has not started.
    /// </summary>
    public static int CountMissingDays(
        IReadOnlyCollection<SprintDailyPoint> daily, DateTime? startDate, DateTime? endDate, DateTime? closedAtUtc, DateTime today, InstallationTimeZone zone)
    {
        var closedDay = closedAtUtc is { } closed ? zone.FromUtc(closed).Date : today;
        var lastDay = new[] { today, endDate ?? today, closedDay }.Min().Date;
        if (startDate?.Date is not { } firstDay || firstDay > lastDay)
            return 0;

        var expectedDays = (lastDay - firstDay).Days + 1;
        return Math.Max(0, expectedDays - daily.Count(point => point.SnapshotDate >= firstDay && point.SnapshotDate <= lastDay));
    }
}
