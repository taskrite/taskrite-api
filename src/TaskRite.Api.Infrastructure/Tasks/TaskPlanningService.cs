using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using ProductColumnDto = TaskRite.Api.Application.ProductColumns.Models.ProductColumnDto;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskPlanningService : ITaskPlanningService
{
    public const int MaxAcceptanceCriteriaLength = 8000;
    public const int MaxNotesLength = 8000;
    public const int MaxEstimateMinutes = 1_000_000;
    public const int MaxWipLimit = 999;

    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly ITaskDetailQueryService _detailQuery;
    private readonly ILogger<TaskPlanningService> _logger;

    public TaskPlanningService(IConfiguration configuration, ITaskDetailQueryService detailQuery, ILogger<TaskPlanningService> logger)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _detailQuery = detailQuery;
        _logger = logger;
    }

    public async Task<OperationResult<TaskDetailResponseDto>> UpdatePlanningAsync(int taskId, int userId, UpdateTaskPlanningRequest? request)
    {
        if (userId <= 0)
            return OperationResult<TaskDetailResponseDto>.Unauthorized("Invalid token");
        if (request == null)
            return OperationResult<TaskDetailResponseDto>.Validation("Invalid request");

        var taskType = TaskPlanningSchema.NormalizeTaskType(request.TaskType);
        if (taskType == null)
            return OperationResult<TaskDetailResponseDto>.Validation("Invalid work type.");
        var criteria = string.IsNullOrWhiteSpace(request.AcceptanceCriteria) ? null : request.AcceptanceCriteria.Trim();
        if (criteria?.Length > MaxAcceptanceCriteriaLength)
            return OperationResult<TaskDetailResponseDto>.Validation($"Acceptance criteria can be at most {MaxAcceptanceCriteriaLength} characters.");
        if (!IsValidEstimate(request.OriginalEstimateMinutes) || !IsValidEstimate(request.RemainingEstimateMinutes))
            return OperationResult<TaskDetailResponseDto>.Validation("Invalid estimate.");

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await using (var dbTx = await connection.BeginTransactionAsync())
            {
                var tx = dbTx;
                try
                {
                    // The epic is locked too, so that it stays an epic until the child is written.
                    await TaskRowLock.TakeAsync(connection, tx, request.ParentTaskId is int parentId ? [taskId, parentId] : [taskId]);
                    var current = await connection.QuerySingleOrDefaultAsync<PlanningSnapshot>(@"
                        SELECT Id, ProductId, TaskType, ParentTaskId, AcceptanceCriteria, OriginalEstimateMinutes, RemainingEstimateMinutes
                        FROM dbo.Tasks
                        WHERE Id = @taskId AND IsDeleted = 0", new { taskId }, tx);
                    if (current == null)
                    {
                        await TaskConcurrency.RollbackAsync(tx);
                        return OperationResult<TaskDetailResponseDto>.NotFound();
                    }
                    if (!await TaskAccessPolicy.HasProductAccessAsync(connection, current.ProductId, userId, transaction: tx)
                        || !await TaskWriteAuthorization.CanEditAsync(connection, taskId, current.ProductId, userId, tx: tx))
                    {
                        await TaskConcurrency.RollbackAsync(tx);
                        return OperationResult<TaskDetailResponseDto>.Forbidden();
                    }

                    var hierarchyError = await ValidateHierarchyAsync(connection, tx, current, taskType, request.ParentTaskId);
                    if (hierarchyError != null)
                    {
                        await TaskConcurrency.RollbackAsync(tx);
                        return OperationResult<TaskDetailResponseDto>.Validation(hierarchyError);
                    }

                    await TaskConcurrency.ArmAsync(_configuration, connection, tx, taskId, userId, request.ExpectedRevision);
                    await connection.ExecuteAsync($@"
                        UPDATE dbo.Tasks
                        SET TaskType = @TaskType,
                            ParentTaskId = @ParentTaskId,
                            AcceptanceCriteria = @AcceptanceCriteria,
                            OriginalEstimateMinutes = @OriginalEstimateMinutes,
                            RemainingEstimateMinutes = @RemainingEstimateMinutes,
                            UpdatedAt = {TurkeySqlTime.Now},
                            UpdatedBy = @UserId
                        WHERE Id = @Id",
                        new
                        {
                            Id = taskId,
                            TaskType = taskType,
                            request.ParentTaskId,
                            AcceptanceCriteria = criteria,
                            request.OriginalEstimateMinutes,
                            request.RemainingEstimateMinutes,
                            UserId = userId
                        }, tx);

                    await TaskHistoryWriter.AddFieldChangesAsync(connection, tx, taskId, userId, FindChanges(current, taskType, criteria, request));
                    await tx.CommitAsync();
                }
                catch
                {
                    await TaskConcurrency.RollbackAsync(tx);
                    throw;
                }
            }
            return await _detailQuery.GetTaskAsync(taskId, userId);
        }
        catch (TaskConcurrencyException ex) { return TaskConcurrency.Failure<TaskDetailResponseDto>(ex); }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to update planning fields for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskDetailResponseDto>.Unexpected("Could not save the planning fields.");
        }
    }

    public async Task<OperationResult<ProductColumnDto>> UpdateWipLimitAsync(int columnId, int userId, UpdateColumnWipLimitRequest? request)
    {
        if (userId <= 0)
            return OperationResult<ProductColumnDto>.Unauthorized("Invalid token");
        var limit = request?.WipLimit;
        if (limit is <= 0 or > MaxWipLimit)
            return OperationResult<ProductColumnDto>.Validation($"The WIP limit must be between 1 and {MaxWipLimit} or left empty.");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await using var dbTx = await connection.BeginLockingTransactionAsync();
            var tx = dbTx;
            var productId = await connection.QuerySingleOrDefaultAsync<int?>(
                $"SELECT ProductId FROM dbo.ProductColumns WHERE Id = @columnId AND IsDeleted = 0{connection.Dialect().ForUpdate()}", new { columnId }, tx);
            if (!productId.HasValue)
                return OperationResult<ProductColumnDto>.NotFound();
            if (!await ProductMutationAccess.AuthorizeAsync(connection, tx, productId.Value, userId, board: true))
                return OperationResult<ProductColumnDto>.Forbidden();
            await connection.ExecuteAsync($@"
                UPDATE dbo.ProductColumns SET WipLimit = @limit, UpdatedAt = {TurkeySqlTime.Now}
                WHERE Id = @columnId AND IsDeleted = 0", new { limit, columnId }, tx);
            var column = await connection.QuerySingleAsync<ProductColumnDto>(@"
                SELECT Id, ProductId, ColumnName, ColumnLabel, ColumnOrder, Icon, Color, Status, IsDefault, WipLimit
                FROM dbo.ProductColumns WHERE Id = @columnId", new { columnId }, tx);
            await tx.CommitAsync();
            return OperationResult<ProductColumnDto>.Success(column);
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to update WIP limit for column {ColumnId}", FailureCode.Of(ex), columnId);
            return OperationResult<ProductColumnDto>.Unexpected("Could not save the WIP limit.");
        }
    }

    public async Task<OperationResult<TaskSprintDto>> UpdateSprintNotesAsync(int sprintId, int userId, UpdateSprintNotesRequest? request)
    {
        if (userId <= 0)
            return OperationResult<TaskSprintDto>.Unauthorized("Invalid token");
        var review = string.IsNullOrWhiteSpace(request?.ReviewNotes) ? null : request!.ReviewNotes!.Trim();
        var retro = string.IsNullOrWhiteSpace(request?.RetrospectiveNotes) ? null : request!.RetrospectiveNotes!.Trim();
        if (review?.Length > MaxNotesLength || retro?.Length > MaxNotesLength)
            return OperationResult<TaskSprintDto>.Validation($"Notes can be at most {MaxNotesLength} characters.");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            var productId = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT ProductId FROM dbo.TaskSprints WHERE Id = @sprintId AND IsDeleted = 0", new { sprintId });
            if (!productId.HasValue)
                return OperationResult<TaskSprintDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId)
                || !await TaskWriteAuthorization.CanManageSprintsAsync(connection, productId.Value, userId))
                return OperationResult<TaskSprintDto>.Forbidden();
            // Notes are not part of the sprint's planning revision: they do not change scope or dates.
            var sprint = await connection.QuerySingleAsync<TaskSprintDto>(@"
                UPDATE dbo.TaskSprints SET ReviewNotes = @review, RetrospectiveNotes = @retro, UpdatedAt = GETDATE(), UpdatedBy = @userId
                WHERE Id = @sprintId AND IsDeleted = 0;
                SELECT Id, ProductId, Name, Goal, Status, CreatedAt, StartDate, EndDate, CapacityPoints, ReviewNotes, RetrospectiveNotes, SprintRevision
                FROM dbo.TaskSprints WHERE Id = @sprintId", new { review, retro, userId, sprintId });
            return OperationResult<TaskSprintDto>.Success(sprint);
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to update notes for sprint {SprintId}", FailureCode.Of(ex), sprintId);
            return OperationResult<TaskSprintDto>.Unexpected("Could not save the sprint notes.");
        }
    }

    private static bool IsValidEstimate(int? minutes) => minutes is null or (>= 0 and <= MaxEstimateMinutes);

    private static List<TaskFieldChange> FindChanges(PlanningSnapshot before, string taskType, string? criteria, UpdateTaskPlanningRequest request)
    {
        var changes = new List<TaskFieldChange>();
        if (!string.Equals(before.TaskType, taskType, StringComparison.Ordinal))
            changes.Add(new("TaskType", before.TaskType, taskType));
        if (before.ParentTaskId != request.ParentTaskId)
            changes.Add(new("ParentTask", before.ParentTaskId?.ToString(), request.ParentTaskId?.ToString()));
        // The criteria text is long, so the history only says that it changed.
        if (!string.Equals(before.AcceptanceCriteria, criteria, StringComparison.Ordinal))
            changes.Add(new("AcceptanceCriteria", null, null));
        if (before.OriginalEstimateMinutes != request.OriginalEstimateMinutes)
            changes.Add(new("OriginalEstimate", before.OriginalEstimateMinutes?.ToString(), request.OriginalEstimateMinutes?.ToString()));
        if (before.RemainingEstimateMinutes != request.RemainingEstimateMinutes)
            changes.Add(new("RemainingEstimate", before.RemainingEstimateMinutes?.ToString(), request.RemainingEstimateMinutes?.ToString()));
        return changes;
    }

    /// <summary>Why the task cannot take this type and parent, or null when it can.</summary>
    private static async Task<string?> ValidateHierarchyAsync(DbConnection connection, DbTransaction tx, PlanningSnapshot task, string taskType, int? parentTaskId)
    {
        if (taskType != "epic" && task.TaskType == "epic")
        {
            var hasChildren = await connection.ExecuteScalarAsync<bool>(
                "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Tasks WHERE ParentTaskId = @Id AND IsDeleted = 0) THEN 1 ELSE 0 END AS bit)",
                new { task.Id }, tx);
            if (hasChildren)
                return "Tasks are linked to this Epic; unlink them before changing its work type.";
        }
        if (!parentTaskId.HasValue)
            return null;
        if (taskType == "epic")
            return "An Epic cannot be linked to another Epic.";
        if (parentTaskId.Value == task.Id)
            return "A task cannot be its own Epic.";
        var parent = await connection.QuerySingleOrDefaultAsync<(int ProductId, string TaskType)?>(
            "SELECT ProductId, TaskType FROM dbo.Tasks WHERE Id = @parentTaskId AND IsDeleted = 0", new { parentTaskId }, tx);
        if (parent == null || parent.Value.ProductId != task.ProductId)
            return "The selected Epic was not found in this product.";
        return parent.Value.TaskType == "epic" ? null : "Only Epics can be selected as the parent.";
    }

    private sealed class PlanningSnapshot
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string TaskType { get; set; } = "task";
        public int? ParentTaskId { get; set; }
        public string? AcceptanceCriteria { get; set; }
        public int? OriginalEstimateMinutes { get; set; }
        public int? RemainingEstimateMinutes { get; set; }
    }
}
