using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskSprintAnalyticsService(IConfiguration configuration, ILogger<TaskSprintAnalyticsService> logger)
{
    private const int MaxPage = 100000;
    private const int MaxPageSize = 250;

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);
    private readonly InstallationTimeZone _timeZone = InstallationTimeZone.From(configuration);

    private const string ClosureProjection = """
        SELECT s.Id SprintId,COALESCE(c.Name,s.Name) Name,COALESCE(c.StartDate,s.StartDate) StartDate,COALESCE(c.EndDate,s.EndDate) EndDate,
          c.CompletedAtUtc,c.PlannedStoryPoints,c.CompletedStoryPoints,c.TotalTasks,c.CompletedTasks,c.IncompleteTasks,
          CAST(CASE WHEN c.SprintId IS NULL THEN 0 ELSE 1 END AS bit) HistoryAvailable
        FROM dbo.TaskSprints s LEFT JOIN dbo.SprintClosures c ON c.SprintId=s.Id AND c.ProductId=s.ProductId
        """;


    public async Task<OperationResult<SprintHistoryPage>> GetHistoryAsync(int productId, int userId, int page, int pageSize, CancellationToken ct = default)
    {
        if (userId <= 0)
            return OperationResult<SprintHistoryPage>.Unauthorized();
        if (productId <= 0 || page is < 1 or > MaxPage || pageSize is < 1 or > MaxPageSize)
            return OperationResult<SprintHistoryPage>.Validation("Invalid paging.");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync(ct);
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
                return OperationResult<SprintHistoryPage>.Forbidden();
            var args = new { productId, Offset = (page - 1) * pageSize, pageSize };
            const string filter = " WHERE s.ProductId=@productId AND s.IsDeleted=0 AND s.Status='completed'";
            var total = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM dbo.TaskSprints s" + filter, args, cancellationToken: ct));
            var items = (await connection.QueryAsync<SprintHistoryItem>(new CommandDefinition(
                // Sprints completed before closures were recorded come last.
                ClosureProjection + filter + " ORDER BY CASE WHEN c.CompletedAtUtc IS NULL THEN 1 ELSE 0 END,c.CompletedAtUtc DESC,s.Id DESC OFFSET @Offset ROWS FETCH NEXT @pageSize ROWS ONLY",
                args,
                cancellationToken: ct))).ToArray();
            var average = await connection.ExecuteScalarAsync<double?>(new CommandDefinition("""
                SELECT AVG(CAST(c.CompletedStoryPoints AS float))
                FROM dbo.SprintClosures c JOIN dbo.TaskSprints s ON s.Id=c.SprintId AND s.ProductId=c.ProductId
                WHERE c.ProductId=@productId AND s.IsDeleted=0
                """, args, cancellationToken: ct));
            return OperationResult<SprintHistoryPage>.Success(new()
            {
                Items = items,
                Page = page,
                TotalCount = total,
                TotalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)),
                AverageVelocity = average
            });
        }
        catch (Exception ex)
        {
            logger.LogError("FailureType={FailureType} Sprint history read failed", FailureCode.Of(ex));
            return OperationResult<SprintHistoryPage>.ServiceUnavailable("Could not load the sprint history.");
        }
    }

    public async Task<OperationResult<SprintAnalyticsResult>> GetAnalyticsAsync(int sprintId, int userId, CancellationToken ct = default)
    {
        if (userId <= 0)
            return OperationResult<SprintAnalyticsResult>.Unauthorized();
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync(ct);
            var sprint = await connection.QuerySingleOrDefaultAsync<AnalyticsSprint>(new CommandDefinition(
                "SELECT Id,ProductId,StartDate,EndDate,Status FROM dbo.TaskSprints WHERE Id=@sprintId AND IsDeleted=0",
                new { sprintId },
                cancellationToken: ct));
            if (sprint is null)
                return OperationResult<SprintAnalyticsResult>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, sprint.ProductId, userId))
                return OperationResult<SprintAnalyticsResult>.Forbidden();
            return OperationResult<SprintAnalyticsResult>.Success(await LoadAnalyticsAsync(connection, sprint, ct));
        }
        catch (Exception ex)
        {
            logger.LogError("FailureType={FailureType} Sprint analytics read failed {SprintId}", FailureCode.Of(ex), sprintId);
            return OperationResult<SprintAnalyticsResult>.ServiceUnavailable("Could not load the sprint analytics.");
        }
    }

    // Trusted worker only: never exposed as an unauthenticated endpoint. No historical backfill.
    internal async Task CaptureActiveAsync(CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var activeSprints = (await connection.QueryAsync<(int Id, int ProductId)>(new CommandDefinition(
            "SELECT s.Id,s.ProductId FROM dbo.TaskSprints s JOIN dbo.Products p ON p.ID=s.ProductId AND p.Deleted_At IS NULL WHERE s.Status='active' AND s.IsDeleted=0",
            cancellationToken: cancellationToken))).ToArray();
        foreach (var sprint in activeSprints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var tx = await connection.BeginLockingTransactionAsync(cancellationToken);
            await SprintPlanningStore.LockProductAsync(tx, sprint.ProductId);
            await SprintPlanningStore.CaptureDailyAsync(connection, tx, sprint.Id, _timeZone);
            await tx.CommitAsync(cancellationToken);
        }
    }

    private async Task<SprintAnalyticsResult> LoadAnalyticsAsync(DbConnection connection, AnalyticsSprint sprint, CancellationToken ct)
    {
        var sprintKey = new { sprintId = sprint.Id, sprint.ProductId };
        var commitment = await connection.QuerySingleOrDefaultAsync<Commitment>(new CommandDefinition("""
            SELECT CalendarDate,CapturedAtUtc,StartDate,EndDate,StoryPoints
            FROM dbo.SprintCommitments WHERE SprintId=@sprintId AND ProductId=@ProductId
            """, sprintKey, cancellationToken: ct));
        var daily = (await connection.QueryAsync<SprintDailyPoint>(new CommandDefinition("""
            SELECT SnapshotDate,ObservedAtUtc,RemainingStoryPoints,CompletedStoryPoints,AddedStoryPoints,RemovedStoryPoints,AddedTasks,RemovedTasks
            FROM dbo.SprintDailySnapshots WHERE SprintId=@sprintId AND ProductId=@ProductId ORDER BY SnapshotDate
            """, sprintKey, cancellationToken: ct))).ToArray();
        var closure = await connection.QuerySingleOrDefaultAsync<SprintHistoryItem>(new CommandDefinition(
            ClosureProjection + " WHERE s.Id=@sprintId AND s.ProductId=@ProductId AND c.SprintId IS NOT NULL",
            sprintKey,
            cancellationToken: ct));
        var today = await connection.ExecuteScalarAsync<DateTime>(new CommandDefinition(
            "SELECT " + InstallationSqlTime.Today(connection.Dialect(), _timeZone), cancellationToken: ct));

        // The worker stores today's point every few minutes, so work finished since then was missing from the burndown.
        // For an active sprint, today's remaining/completed points are read live; nothing is written here.
        if (sprint.Status == "active")
        {
            var live = await connection.QuerySingleAsync<(long Remaining, long Done)>(new CommandDefinition(SprintPlanningStore.ProgressSql(), sprintKey, cancellationToken: ct));
            daily = SprintBurndown.WithLiveToday(daily, today.Date, live);
        }

        var scheduleChanged = commitment is not null && (commitment.StartDate != sprint.StartDate || commitment.EndDate != sprint.EndDate);
        var commitmentValid = !scheduleChanged && commitment is not null && commitment.CalendarDate == sprint.StartDate?.Date;
        var missingDays = SprintBurndown.CountMissingDays(daily, sprint.StartDate, sprint.EndDate, closure?.CompletedAtUtc, today, _timeZone);
        return new SprintAnalyticsResult
        {
            SprintId = sprint.Id,
            StartDate = sprint.StartDate,
            EndDate = sprint.EndDate,
            CalendarTimeZone = _timeZone.Id,
            CommittedStoryPoints = commitment?.StoryPoints,
            CommitmentCapturedAtUtc = commitment?.CapturedAtUtc,
            HistoryAvailable = daily.Length > 0,
            HistoryComplete = daily.Length > 0 && missingDays == 0 && commitmentValid,
            CommitmentValid = commitmentValid,
            ScheduleChanged = scheduleChanged,
            MissingDays = missingDays,
            Daily = daily,
            Closure = closure
        };
    }

    private sealed record AnalyticsSprint(int Id, int ProductId, DateTime? StartDate, DateTime? EndDate, string? Status);
    private sealed record Commitment(DateTime CalendarDate, DateTime CapturedAtUtc, DateTime? StartDate, DateTime? EndDate, long StoryPoints);
}
