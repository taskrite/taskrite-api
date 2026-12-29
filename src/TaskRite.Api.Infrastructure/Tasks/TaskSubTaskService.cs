using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskSubTaskService : ITaskSubTaskService
{
    private readonly TaskRiteDatabase _database;
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<TaskSubTaskService> _logger;

    public TaskSubTaskService(
        IConfiguration configuration,
        IRealtimeNotifier realtime,
        ILogger<TaskSubTaskService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _realtime = realtime;
        _logger = logger;
    }

    public async Task<OperationResult<IReadOnlyList<TaskSubTaskResult>>> ListAsync(int taskId, int userId)
    {
        try
        {
            var access = await AuthorizeTaskAccessAsync(taskId, userId);
            if (!access.Succeeded)
            {
                return Denied<IReadOnlyList<TaskSubTaskResult>>(access);
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var subtasks = await connection.QueryAsync<TaskSubTaskResult>(
                @"
                    SELECT Id, TaskId, Title, IsCompleted, Assignee, AssigneeId, CreatedAt, CompletedAt
                    FROM TaskSubTasks
                    WHERE TaskId = @TaskId
                    ORDER BY Id ASC",
                new { TaskId = taskId });

            return OperationResult<IReadOnlyList<TaskSubTaskResult>>.Success(
                subtasks.Select(row => new TaskSubTaskResult
                {
                    Id = row.Id,
                    TaskId = row.TaskId,
                    Title = row.Title ?? string.Empty,
                    IsCompleted = row.IsCompleted,
                    Assignee = row.Assignee ?? string.Empty,
                    AssigneeId = row.AssigneeId,
                    CreatedAt = row.CreatedAt,
                    CompletedAt = row.CompletedAt
                }).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load subtasks for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<IReadOnlyList<TaskSubTaskResult>>.Unexpected("Could not load subtasks");
        }
    }

    public async Task<OperationResult<CreateTaskSubTaskResult>> CreateAsync(int taskId, int userId, AddSubTaskRequest request)
    {
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Title))
            {
                return OperationResult<CreateTaskSubTaskResult>.Validation("Subtask title is required!");
            }

            var access = await AuthorizeTaskAccessAsync(taskId, userId);
            if (!access.Succeeded)
            {
                return Denied<CreateTaskSubTaskResult>(access);
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var subtaskId = await connection.ExecuteScalarAsync<int>(
                $@"
                    INSERT INTO TaskSubTasks (TaskId, Title, IsCompleted, Assignee, AssigneeId, CreatedAt, CreatedBy)
                    VALUES (@TaskId, @Title, 0, @Assignee, @AssigneeId, {TurkeySqlTime.Now}, @UserId){_database.Dialect.ReturnIdentity("Id")}",
                new
                {
                    TaskId = taskId,
                    Title = request.Title,
                    Assignee = request.Assignee ?? string.Empty,
                    request.AssigneeId,
                    UserId = userId
                });

            var actor = await TaskHistoryWriter.GetActorAsync(connection, userId);
            await TaskHistoryWriter.AddAsync(
                connection,
                actor,
                taskId,
                "SubTask Created",
                fieldChanged: "SubTask",
                newValue: request.Title,
                notes: $"Subtask created (ID: {subtaskId})");

            await BroadcastAsync(
                access.Value,
                "TaskSubTaskCreated",
                new
                {
                    Id = subtaskId,
                    TaskId = taskId,
                    Title = request.Title,
                    IsCompleted = false,
                    Assignee = request.Assignee ?? string.Empty,
                    AssigneeId = request.AssigneeId ?? 0,
                    CreatedAt = DateTime.UtcNow.ToString("o"),
                    CreatedBy = actor.Name
                },
                "FailureType={FailureType} Failed to broadcast subtask create for task {TaskId}",
                taskId);

            return OperationResult<CreateTaskSubTaskResult>.Success(new CreateTaskSubTaskResult { Id = subtaskId });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to create subtask for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<CreateTaskSubTaskResult>.Unexpected("Could not create the subtask");
        }
    }

    public async Task<OperationResult> UpdateAsync(int taskId, int subTaskId, int userId, UpdateSubTaskRequest request)
    {
        try
        {
            var access = await AuthorizeTaskAccessAsync(taskId, userId);
            if (!access.Succeeded)
            {
                return Denied(access);
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var existing = await connection.QueryFirstOrDefaultAsync<SubTaskSnapshot>(
                @"
                    SELECT Id, Title, IsCompleted, Assignee, AssigneeId
                    FROM TaskSubTasks
                    WHERE Id = @Id AND TaskId = @TaskId",
                new { Id = subTaskId, TaskId = taskId });

            if (existing == null)
            {
                return OperationResult.NotFound("Subtask not found");
            }

            await connection.ExecuteAsync(
                $@"
                    UPDATE TaskSubTasks
                    SET
                        Title = @Title,
                        IsCompleted = @IsCompleted,
                        Assignee = @Assignee,
                        AssigneeId = @AssigneeId,
                        CompletedAt = CASE WHEN @IsCompleted = 1 AND CompletedAt IS NULL THEN {TurkeySqlTime.Now} WHEN @IsCompleted = 0 THEN NULL ELSE CompletedAt END,
                        CompletedBy = CASE WHEN @IsCompleted = 1 AND CompletedBy IS NULL THEN @UserId WHEN @IsCompleted = 0 THEN NULL ELSE CompletedBy END
                    WHERE Id = @Id AND TaskId = @TaskId",
                new
                {
                    Id = subTaskId,
                    TaskId = taskId,
                    Title = request.Title,
                    IsCompleted = request.IsCompleted ? 1 : 0,
                    Assignee = request.Assignee ?? string.Empty,
                    request.AssigneeId,
                    UserId = userId
                });

            var actor = await TaskHistoryWriter.GetActorAsync(connection, userId);
            await RecordChangesAsync(connection, actor, taskId, existing, request);

            await BroadcastAsync(
                access.Value,
                "TaskSubTaskUpdated",
                new
                {
                    Id = subTaskId,
                    TaskId = taskId,
                    Title = request.Title,
                    IsCompleted = request.IsCompleted,
                    Assignee = request.Assignee ?? string.Empty,
                    AssigneeId = request.AssigneeId ?? 0,
                    UpdatedAt = DateTime.UtcNow.ToString("o"),
                    UpdatedBy = actor.Name
                },
                "FailureType={FailureType} Failed to broadcast subtask update for task {TaskId}",
                taskId);

            return OperationResult.Success("Subtask updated");
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to update subtask {SubTaskId} for task {TaskId}", FailureCode.Of(ex), subTaskId, taskId);
            return OperationResult.Unexpected("Could not update the subtask");
        }
    }

    public async Task<OperationResult> DeleteAsync(int taskId, int subTaskId, int userId)
    {
        try
        {
            var access = await AuthorizeTaskAccessAsync(taskId, userId);
            if (!access.Succeeded)
            {
                return Denied(access);
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var existing = await connection.QueryFirstOrDefaultAsync<SubTaskSnapshot>(
                @"
                    SELECT Id, Title, IsCompleted, Assignee
                    FROM TaskSubTasks
                    WHERE Id = @Id AND TaskId = @TaskId",
                new { Id = subTaskId, TaskId = taskId });

            if (existing == null)
            {
                return OperationResult.NotFound("Subtask not found");
            }

            await connection.ExecuteAsync(
                "DELETE FROM TaskSubTasks WHERE Id = @Id AND TaskId = @TaskId",
                new { Id = subTaskId, TaskId = taskId });

            var actor = await TaskHistoryWriter.GetActorAsync(connection, userId);
            await TaskHistoryWriter.AddAsync(
                connection,
                actor,
                taskId,
                "SubTask Deleted",
                fieldChanged: "SubTask",
                oldValue: existing.Title,
                notes: $"Subtask deleted (ID: {subTaskId})");

            await BroadcastAsync(
                access.Value,
                "TaskSubTaskDeleted",
                new { Id = subTaskId, TaskId = taskId },
                "FailureType={FailureType} Failed to broadcast subtask delete for task {TaskId}",
                taskId);

            return OperationResult.Success("Subtask deleted");
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to delete subtask {SubTaskId} for task {TaskId}", FailureCode.Of(ex), subTaskId, taskId);
            return OperationResult.Unexpected("Could not delete the subtask");
        }
    }

    /// <summary>One history row per changed field.</summary>
    private static async Task RecordChangesAsync(
        DbConnection connection,
        TaskActor actor,
        int taskId,
        SubTaskSnapshot before,
        UpdateSubTaskRequest request)
    {
        if (before.Title != request.Title)
        {
            await TaskHistoryWriter.AddAsync(
                connection,
                actor,
                taskId,
                "SubTask Updated",
                fieldChanged: "SubTask.Title",
                oldValue: before.Title,
                newValue: request.Title,
                notes: $"Subtask updated (ID: {before.Id})");
        }

        if (before.IsCompleted != request.IsCompleted)
        {
            await TaskHistoryWriter.AddAsync(
                connection,
                actor,
                taskId,
                request.IsCompleted ? "SubTask Completed" : "SubTask Reopened",
                fieldChanged: "SubTask.IsCompleted",
                oldValue: before.IsCompleted.ToString(),
                newValue: request.IsCompleted.ToString(),
                notes: $"Subtask status changed (ID: {before.Id}, Title: {request.Title})");
        }

        var newAssignee = request.Assignee ?? string.Empty;
        if (before.Assignee != newAssignee)
        {
            await TaskHistoryWriter.AddAsync(
                connection,
                actor,
                taskId,
                "SubTask Updated",
                fieldChanged: "SubTask.Assignee",
                oldValue: before.Assignee,
                newValue: newAssignee,
                notes: $"Subtask assignee changed (ID: {before.Id}, Title: {request.Title})");
        }
    }

    // Best effort: the change is already stored, so a realtime failure is logged and not returned.
    private async Task BroadcastAsync(int productId, string eventName, object payload, string failureMessage, int taskId)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(productId)).SendAsync(eventName, payload);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(failureMessage, FailureCode.Of(ex), taskId);
        }
    }

    /// <summary>The product of the parent task, or why the caller may not reach it.</summary>
    private async Task<OperationResult<int>> AuthorizeTaskAccessAsync(int taskId, int userId)
    {
        if (userId == 0)
        {
            return OperationResult<int>.Unauthorized("Invalid token");
        }

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();

        var productId = await connection.QueryFirstOrDefaultAsync<int?>(
            "SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0",
            new { Id = taskId });

        if (productId == null)
        {
            return OperationResult<int>.NotFound("Task not found");
        }

        return await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId)
            ? OperationResult<int>.Success(productId.Value)
            : OperationResult<int>.Forbidden("You do not have permission for this task");
    }

    private static OperationResult Denied(OperationResult<int> access) => access.ErrorType switch
    {
        OperationErrorType.Unauthorized => OperationResult.Unauthorized(access.Message),
        OperationErrorType.NotFound => OperationResult.NotFound(access.Message),
        _ => OperationResult.Forbidden(access.Message)
    };

    private static OperationResult<T> Denied<T>(OperationResult<int> access) => access.ErrorType switch
    {
        OperationErrorType.Unauthorized => OperationResult<T>.Unauthorized(access.Message),
        OperationErrorType.NotFound => OperationResult<T>.NotFound(access.Message),
        _ => OperationResult<T>.Forbidden(access.Message)
    };

    private sealed class SubTaskSnapshot
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public bool IsCompleted { get; set; }
        public string Assignee { get; set; } = string.Empty;
        public int? AssigneeId { get; set; }
    }
}
