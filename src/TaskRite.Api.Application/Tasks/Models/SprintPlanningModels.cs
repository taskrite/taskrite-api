namespace TaskRite.Api.Application.Tasks.Models;

public sealed class UpdateSprintScheduleRequest
{
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public long? ExpectedSprintRevision { get; set; }
}

public sealed class SprintTaskRevision
{
    public int TaskId { get; set; }
    public long SprintRevision { get; set; }
    public string? Revision { get; set; }
}

public sealed class SprintScheduleResult
{
    public int Id { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public long SprintRevision { get; set; }
}

public sealed class SprintHistoryItem
{
    public int SprintId { get; set; }
    public string Name { get; set; } = "";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public long? PlannedStoryPoints { get; set; }
    public long? CompletedStoryPoints { get; set; }
    public int? TotalTasks { get; set; }
    public int? CompletedTasks { get; set; }
    public int? IncompleteTasks { get; set; }
    public bool HistoryAvailable { get; set; }
    public double? CompletionPercent => TotalTasks is > 0 ? Math.Round(100.0 * CompletedTasks!.Value / TotalTasks.Value, 1) : HistoryAvailable ? 0 : null;
}

public sealed class SprintHistoryPage
{
    public IReadOnlyList<SprintHistoryItem> Items { get; set; } = [];
    public int Page { get; set; }
    public int TotalCount { get; set; }
    public int TotalPages { get; set; }
    public double? AverageVelocity { get; set; }
}

public sealed class SprintDailyPoint
{
    public DateTime SnapshotDate { get; set; }
    public DateTime ObservedAtUtc { get; set; }
    public long RemainingStoryPoints { get; set; }
    public long CompletedStoryPoints { get; set; }
    public long AddedStoryPoints { get; set; }
    public long RemovedStoryPoints { get; set; }
    public int AddedTasks { get; set; }
    public int RemovedTasks { get; set; }
}

public sealed class SprintAnalyticsResult
{
    public int SprintId { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string CalendarTimeZone { get; set; } = string.Empty;
    public long? CommittedStoryPoints { get; set; }
    public DateTime? CommitmentCapturedAtUtc { get; set; }
    public bool HistoryAvailable { get; set; }
    public bool HistoryComplete { get; set; }
    public bool CommitmentValid { get; set; }
    public bool ScheduleChanged { get; set; }
    public int MissingDays { get; set; }
    public IReadOnlyList<SprintDailyPoint> Daily { get; set; } = [];
    public SprintHistoryItem? Closure { get; set; }
}
