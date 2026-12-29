using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Tasks;

// Task creation.
public sealed partial class TaskCommandService
{
    private const string EpicNotFound = "The selected Epic was not found in this product.";

    public async Task<OperationResult<CreateSubTaskResponseDto>> CreateTaskAsync(CreateTaskRequest request, int userId)
    {
        try
        {
            var incomplete = CheckRequiredFields<CreateSubTaskResponseDto>(request.Title, request.ProductColumnId, userId);
            if (incomplete != null)
            {
                return incomplete;
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, request.ProductId, userId))
            {
                return OperationResult<CreateSubTaskResponseDto>.Forbidden("You do not have access to this product");
            }

            var planning = NewTaskPlanning.From(request);
            var invalidReason = await FindInvalidReferenceAsync(connection, request, planning);
            if (invalidReason != null)
            {
                return OperationResult<CreateSubTaskResponseDto>.Validation(invalidReason);
            }

            var saved = await SaveNewTaskAsync(connection, request, planning, userId);
            if (!saved.Succeeded)
            {
                return OperationResult<CreateSubTaskResponseDto>.Validation(saved.Message!);
            }

            var task = saved.Value!;
            if (!task.OutboxAdopted)
                await PersonalWorkNotifications.AssignmentCommittedAsync(connection, _notifications, _logger, request.ProductId, task.Id, userId, null, task.Assignee.LegacyUserId);
            await PublishTaskCreatedAsync(request, task);

            return OperationResult<CreateSubTaskResponseDto>.Success(new CreateSubTaskResponseDto
            {
                id = task.Id,
                Revision = task.Revision,
                message = "Task created"
            });
        }
        catch (NotificationOutboxUnavailableException) { return OperationResult<CreateSubTaskResponseDto>.ServiceUnavailable("Notification outbox unavailable."); }
        catch
        {
            return OperationResult<CreateSubTaskResponseDto>.Conflict("Could not create the task");
        }
    }

    /// <summary>The message for the first field that is invalid or points outside the product; null when all are fine.</summary>
    private static async Task<string?> FindInvalidReferenceAsync(DbConnection connection, CreateTaskRequest request, NewTaskPlanning planning)
    {
        if (planning.TaskType == null)
        {
            return "Invalid work type.";
        }

        if (planning.AcceptanceCriteria?.Length > TaskPlanningService.MaxAcceptanceCriteriaLength)
        {
            return "Acceptance criteria are too long.";
        }

        // An epic cannot be placed under another epic.
        if (request.ParentTaskId.HasValue && planning.TaskType == "epic")
        {
            return EpicNotFound;
        }

        if (!await TaskSprintLookup.SprintsBelongToProductAsync(connection, request.SprintIds, request.ProductId))
        {
            return "Invalid sprint selection";
        }

        return null;
    }

    /// <summary>Checks the column and the epic with their rows locked, so that neither changes before the task is written.</summary>
    private static async Task<string?> LockPlaceAsync(DbConnection connection, DbTransaction tx, CreateTaskRequest request)
    {
        if (!await TaskColumnLock.TakeAsync(connection, tx, request.ProductColumnId!.Value, request.ProductId))
            return "Invalid column selection";
        if (request.ParentTaskId.HasValue && !await LockEpicAsync(connection, tx, request.ParentTaskId.Value, request.ProductId))
            return EpicNotFound;
        return null;
    }

    private static async Task<bool> LockEpicAsync(DbConnection connection, DbTransaction tx, int taskId, int productId)
    {
        var d = connection.Dialect();
        return await connection.QuerySingleOrDefaultAsync<int?>($@"
            SELECT Id FROM dbo.Tasks{d.Hint("HOLDLOCK")}
            WHERE Id = @taskId AND ProductId = @productId AND IsDeleted = 0 AND TaskType = 'epic'{d.ForShare()}",
            new { taskId, productId }, tx) != null;
    }

    /// <summary>Writes the task, its sprints, its history and the outbox message in one transaction.</summary>
    private async Task<OperationResult<CreatedTask>> SaveNewTaskAsync(
        DbConnection connection, CreateTaskRequest request, NewTaskPlanning planning, int userId)
    {
        await using var dbTx = await connection.BeginTransactionAsync();
        var tx = dbTx;

        try
        {
            var invalidPlace = await LockPlaceAsync(connection, tx, request);
            if (invalidPlace != null)
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<CreatedTask>.Validation(invalidPlace);
            }

            var resolved = await TaskAssigneeResolver.ResolveWithUserFallbackAsync(connection, tx, request.ProductId,
                new AssigneeSelection(request.AssigneePrincipalId, request.AssigneeId, request.Assignee));
            if (!resolved.Succeeded)
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<CreatedTask>.Validation(resolved.Message!);
            }

            var assignee = resolved.Value!;
            var taskId = await InsertTaskAsync(connection, tx, request, planning, assignee, userId);
            await InsertSprintAssignmentsAsync(connection, tx, taskId, request.SprintIds, userId);

            var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
            await TaskHistoryWriter.AddEventAsync(connection, taskId, actor, "Task Created", "Task created", tx);

            var revision = await TaskConcurrency.ReadAsync(_configuration, connection, taskId, tx);
            var outboxAdopted = await PersonalWorkOutbox.AssignmentAsync(_configuration, connection, tx, request.ProductId, taskId, userId, null, assignee.LegacyUserId, revision);
            await tx.CommitAsync();

            return OperationResult<CreatedTask>.Success(new CreatedTask(taskId, revision, assignee, outboxAdopted));
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    private static Task<int> InsertTaskAsync(
        DbConnection connection, DbTransaction tx, CreateTaskRequest request, NewTaskPlanning planning, TaskAssignee assignee, int userId)
    {
        return connection.ExecuteScalarAsync<int>($@"
            INSERT INTO Tasks
            (
                ProductId, Title, Description, ProductColumnId, Priority,
                Assignee, AssigneeId, AssigneePrincipalId, DueDate, Tags,
                StoryPoints, BacklogOrder, TaskType, ParentTaskId, AcceptanceCriteria,
                CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted
            )
            VALUES
            (
                @ProductId, @Title, @Description, @ProductColumnId, @Priority,
                @Assignee, @AssigneeId, @AssigneePrincipalId, CAST(@DueDate AS datetime2), @Tags,
                @StoryPoints, @BacklogOrder, @TaskType, @ParentTaskId, @AcceptanceCriteria,
                {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, @UserId, @UserId, 0
            ){connection.Dialect().ReturnIdentity("Id")}",
            new
            {
                request.ProductId,
                request.Title,
                Description = request.Description ?? "",
                request.ProductColumnId,
                Priority = request.Priority ?? TaskFieldChanges.DefaultPriority,
                Assignee = assignee.DisplayName,
                AssigneeId = assignee.LegacyUserId,
                AssigneePrincipalId = assignee.PrincipalId,
                request.DueDate,
                Tags = TaskFieldChanges.SerializeTags(request.Tags),
                request.StoryPoints,
                request.BacklogOrder,
                planning.TaskType,
                request.ParentTaskId,
                planning.AcceptanceCriteria,
                UserId = userId
            },
            tx);
    }

    private static async Task InsertSprintAssignmentsAsync(
        DbConnection connection, DbTransaction tx, int taskId, IEnumerable<int>? sprintIds, int userId)
    {
        foreach (var sprintId in (sprintIds ?? []).Distinct())
        {
            await connection.ExecuteAsync(@"
                INSERT INTO TaskSprintAssignments
                (TaskId, SprintId, AddedAt, AddedBy, IsDeleted)
                VALUES
                (@TaskId, @SprintId, SYSUTCDATETIME(), @UserId, 0)",
                new { TaskId = taskId, SprintId = sprintId, UserId = userId },
                tx);
        }
    }

    private async Task PublishTaskCreatedAsync(CreateTaskRequest request, CreatedTask task)
    {
        var sprintIds = request.SprintIds ?? new List<int>();
        var createdEvent = new
        {
            Id = task.Id,
            Revision = task.Revision,
            ProductId = request.ProductId,
            Title = request.Title,
            Description = request.Description,
            ProductColumnId = request.ProductColumnId,
            Priority = request.Priority,
            Assignee = task.Assignee.DisplayName,
            AssigneeId = task.Assignee.LegacyUserId,
            AssigneePrincipalId = task.Assignee.PrincipalId,
            AssigneeType = task.Assignee.Principal?.PrincipalType,
            AssigneeUserId = task.Assignee.Principal?.UserId,
            DueDate = request.DueDate,
            Tags = TaskFieldChanges.SerializeTags(request.Tags),
            CreatedAt = DateTime.UtcNow.ToString("o"),
            UpdatedAt = DateTime.UtcNow.ToString("o"),
            StoryPoints = request.StoryPoints,
            BacklogOrder = request.BacklogOrder,
            SprintIds = sprintIds,
            Sprints = sprintIds.Select(s => new { Id = s }).ToList(),
            Comments = new List<object>(),
            Attachments = new List<object>()
        };

        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(request.ProductId)).SendAsync("TaskCreated", createdEvent);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Failed to publish TaskCreated realtime event for task {TaskId}.", FailureCode.Of(ex), task.Id);
        }
    }

    private sealed record CreatedTask(int Id, string? Revision, TaskAssignee Assignee, bool OutboxAdopted);

    /// <summary>Planning fields after normalization. <see cref="TaskType"/> is null when the requested type is unknown.</summary>
    private sealed record NewTaskPlanning(string? TaskType, string? AcceptanceCriteria)
    {
        public static NewTaskPlanning From(CreateTaskRequest request) => new(
            request.TaskType == null ? "task" : TaskPlanningSchema.NormalizeTaskType(request.TaskType),
            string.IsNullOrWhiteSpace(request.AcceptanceCriteria) ? null : request.AcceptanceCriteria.Trim());
    }
}
