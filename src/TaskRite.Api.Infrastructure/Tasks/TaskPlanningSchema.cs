namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// SQL fragments for the business-analysis planning fields added by migration 0070: work type, parent epic,
/// acceptance criteria, estimates and the number of open tasks blocking a task.
/// </summary>
public static class TaskPlanningSchema
{
    public static readonly string[] TaskTypes = ["story", "bug", "task", "epic"];

    /// <summary>Select-list columns, each followed by a comma, for a query over <c>Tasks</c> aliased <paramref name="alias"/>.</summary>
    public static string Columns(string alias = "t") => $@"
            {alias}.TaskType,
            {alias}.ParentTaskId,
            (SELECT parent.Title FROM dbo.Tasks parent WHERE parent.Id = {alias}.ParentTaskId AND parent.IsDeleted = 0) AS ParentTaskTitle,
            {alias}.AcceptanceCriteria,
            {alias}.OriginalEstimateMinutes,
            {alias}.RemainingEstimateMinutes,
            {OpenBlockerCount(alias)} AS OpenBlockerCount,";

    /// <summary>GROUP BY additions for queries that group on task columns.</summary>
    public static string GroupBy(string alias = "t") =>
        $", {alias}.TaskType, {alias}.ParentTaskId, {alias}.AcceptanceCriteria, {alias}.OriginalEstimateMinutes, {alias}.RemainingEstimateMinutes";

    /// <summary>Blocking tasks that are neither deleted nor in a "done" column.</summary>
    public static string OpenBlockerCount(string alias = "t") => $@"(SELECT COUNT(1)
                FROM dbo.TaskDependencies dep
                INNER JOIN dbo.Tasks blocker ON blocker.Id = dep.BlockingTaskId AND blocker.IsDeleted = 0
                LEFT JOIN dbo.ProductColumns blockerColumn ON blockerColumn.Id = blocker.ProductColumnId
                WHERE dep.BlockedTaskId = {alias}.Id
                  AND LOWER(LTRIM(RTRIM(ISNULL(blockerColumn.Status, '')))) <> 'done')";

    public static string? NormalizeTaskType(string? value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return Array.IndexOf(TaskTypes, normalized) >= 0 ? normalized : null;
    }
}
