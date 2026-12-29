using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Changes a single field of a task: its board column or its assignee.</summary>
public sealed class TaskFieldMutationService : ITaskFieldMutationService
{
    private readonly INotificationDispatcher? _notifications;
    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<TaskFieldMutationService> _logger;

    public TaskFieldMutationService(
        IConfiguration configuration,
        IRealtimeNotifier realtime,
        ILogger<TaskFieldMutationService> logger, INotificationDispatcher? notifications = null)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _realtime = realtime;
        _logger = logger;
        _notifications = notifications;
    }

    public async Task<OperationResult<SuccessResponseDto>> UpdateColumnAsync(
        int taskId,
        int userId,
        UpdateTaskColumnRequest? request)
    {
        if (request?.ProductColumnId == null || request.ProductColumnId <= 0)
        {
            return OperationResult<SuccessResponseDto>.Validation("Select a valid column!");
        }

        if (userId == 0)
        {
            return OperationResult<SuccessResponseDto>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var task = await LoadTaskAsync(connection, taskId);
            if (task == null)
            {
                return OperationResult<SuccessResponseDto>.NotFound();
            }

            if (!await CanEditTaskAsync(connection, task, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden();
            }

            var targetColumn = await GetProductColumnAsync(connection, task.ProductId, request.ProductColumnId.Value);
            if (targetColumn == null)
            {
                return OperationResult<SuccessResponseDto>.Validation("Invalid column selection");
            }

            if (!TaskConcurrency.Enabled(_configuration) && task.ProductColumnId == targetColumn.Id)
            {
                return AlreadyUpToDate("The task is already in this column");
            }

            var saved = await SaveColumnAsync(connection, task, targetColumn, userId, request.ExpectedRevision);
            if (!saved.Succeeded)
            {
                return OperationResult<SuccessResponseDto>.Validation(saved.Message!);
            }

            var updatedTask = saved.Value;

            if (updatedTask != null)
            {
                await PublishTaskUpdatedAsync(connection, updatedTask);
            }
            if (task.ProductColumnId != targetColumn.Id)
                await TaskWatcherNotifications.NotifyAsync(connection, _notifications, _logger, taskId, userId, TaskWatcherNotifications.MovedKind);

            return Updated("Task column updated", updatedTask);
        }
        catch (NotificationOutboxUnavailableException) { return OperationResult<SuccessResponseDto>.ServiceUnavailable("Notification outbox unavailable."); }
        catch (TaskConcurrencyException ex) { return TaskConcurrency.Failure<SuccessResponseDto>(ex); }
        catch (DbException) when (TaskConcurrency.Enabled(_configuration)) { return OperationResult<SuccessResponseDto>.ServiceUnavailable("Task store unavailable."); }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to update task column for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<SuccessResponseDto>.Unexpected("Could not update the task column");
        }
    }

    public async Task<OperationResult<SuccessResponseDto>> UpdateAssigneeAsync(
        int taskId,
        int userId,
        UpdateTaskAssigneeRequest? request)
    {
        if (request == null)
        {
            return OperationResult<SuccessResponseDto>.Validation("Select a valid assignee!");
        }

        var selection = new AssigneeSelection(request.AssigneePrincipalId, request.AssigneeId, request.Assignee);
        if (selection.IsSet && (selection.PrincipalId ?? 0) <= 0 && (selection.UserId ?? 0) <= 0)
        {
            return OperationResult<SuccessResponseDto>.Validation("Select a valid assignee!");
        }

        if (userId == 0)
        {
            return OperationResult<SuccessResponseDto>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var task = await LoadTaskAsync(connection, taskId);
            if (task == null)
            {
                return OperationResult<SuccessResponseDto>.NotFound();
            }

            if (!await CanEditTaskAsync(connection, task, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden();
            }

            var saved = await SaveAssigneeAsync(connection, taskId, userId, selection, request.ExpectedRevision);
            if (!saved.Succeeded)
            {
                return saved.ErrorType == OperationErrorType.NotFound
                    ? OperationResult<SuccessResponseDto>.NotFound()
                    : OperationResult<SuccessResponseDto>.Validation(saved.Message!);
            }

            var change = saved.Value;
            if (change == null)
            {
                return AlreadyUpToDate("The task assignee is already up to date");
            }

            if (!change.OutboxAdopted)
                await PersonalWorkNotifications.AssignmentCommittedAsync(connection, _notifications, _logger, change.ProductId, taskId, userId, change.PreviousUserId, change.NewUserId);
            if (change.UpdatedTask != null)
            {
                await PublishTaskUpdatedAsync(connection, change.UpdatedTask);
            }

            return Updated("Task assignee updated", change.UpdatedTask);
        }
        catch (NotificationOutboxUnavailableException) { return OperationResult<SuccessResponseDto>.ServiceUnavailable("Notification outbox unavailable."); }
        catch (TaskConcurrencyException ex) { return TaskConcurrency.Failure<SuccessResponseDto>(ex); }
        catch (DbException) when (TaskConcurrency.Enabled(_configuration)) { return OperationResult<SuccessResponseDto>.ServiceUnavailable("Task store unavailable."); }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to update task assignee for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<SuccessResponseDto>.Unexpected("Could not update the task assignee");
        }
    }

    private Task<TaskFieldSnapshot?> LoadTaskAsync(DbConnection connection, int taskId, DbTransaction? transaction = null)
        => TaskFieldSnapshotReader.LoadAsync(_configuration, connection, taskId, transaction);

    private static async Task<bool> CanEditTaskAsync(DbConnection connection, TaskFieldSnapshot task, int userId)
        => await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId)
            && await TaskWriteAuthorization.CanEditAsync(connection, task.Id, task.ProductId, userId);

    private static OperationResult<SuccessResponseDto> AlreadyUpToDate(string message)
        => OperationResult<SuccessResponseDto>.Success(new SuccessResponseDto { Message = message, Success = true });

    private OperationResult<SuccessResponseDto> Updated(string message, TaskFieldSnapshot? updatedTask)
        => OperationResult<SuccessResponseDto>.Success(new SuccessResponseDto
        {
            Message = message,
            Revision = updatedTask?.Revision,
            Task = TaskConcurrency.Enabled(_configuration) ? updatedTask : null,
            Success = true
        });

    private async Task<OperationResult<TaskFieldSnapshot?>> SaveColumnAsync(
        DbConnection connection,
        TaskFieldSnapshot task,
        ProductColumnRow targetColumn,
        int userId,
        string? expectedRevision)
    {
        await using var dbTx = await connection.BeginTransactionAsync();
        var tx = dbTx;

        try
        {
            // Checked again under the lock: the column may have been deleted since it was read.
            if (!await TaskColumnLock.TakeAsync(connection, tx, targetColumn.Id, task.ProductId))
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<TaskFieldSnapshot?>.Validation("Invalid column selection");
            }

            await TaskConcurrency.ArmAsync(_configuration, connection, tx, task.Id, userId, expectedRevision);
            await connection.ExecuteAsync($@"
                UPDATE Tasks
                SET ProductColumnId = @ProductColumnId,
                    CompletionAt = CASE WHEN LOWER(LTRIM(RTRIM(ISNULL(@Status, '')))) = 'done' THEN {TurkeySqlTime.Now} ELSE NULL END,
                    UpdatedAt = {TurkeySqlTime.Now},
                    UpdatedBy = @UserId
                WHERE Id = @Id",
                new
                {
                    Id = task.Id,
                    ProductColumnId = targetColumn.Id,
                    Status = targetColumn.Status,
                    UserId = userId
                },
                tx);

            var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
            await TaskHistoryWriter.AddFieldChangeAsync(connection, task.Id, actor,
                new TaskFieldChange("ProductColumn", task.ColumnLabel, targetColumn.ColumnLabel), tx);

            var updatedTask = await LoadTaskAsync(connection, task.Id, tx);
            await tx.CommitAsync();
            return OperationResult<TaskFieldSnapshot?>.Success(updatedTask);
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    /// <summary>Writes the assignee, the history and the outbox message in one transaction.</summary>
    /// <returns>The change; null when the task already had this assignee and nothing was written.</returns>
    private async Task<OperationResult<AssigneeChange?>> SaveAssigneeAsync(
        DbConnection connection,
        int taskId,
        int userId,
        AssigneeSelection selection,
        string? expectedRevision)
    {
        await using var dbTx = await connection.BeginTransactionAsync();
        var tx = dbTx;

        try
        {
            await TaskConcurrency.ArmAsync(_configuration, connection, tx, taskId, userId, expectedRevision);
            // Lock the row and read it again: the previous assignee must be the one this change replaces.
            await TaskRowLock.TakeAsync(connection, tx, taskId);
            var task = await LoadTaskAsync(connection, taskId, tx);
            if (task == null)
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<AssigneeChange?>.NotFound();
            }

            var resolved = await TaskAssigneeResolver.ResolveAsync(connection, tx, task.ProductId, selection);
            if (!resolved.Succeeded)
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<AssigneeChange?>.Validation(resolved.Message!);
            }

            var assignee = resolved.Value!;
            var displayName = GetDisplayName(assignee, selection);
            if (!TaskConcurrency.Enabled(_configuration) && IsAssignedTo(task, assignee, displayName))
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<AssigneeChange?>.Success(null);
            }

            await connection.ExecuteAsync($@"
                UPDATE Tasks
                SET Assignee = @Assignee,
                    AssigneeId = @AssigneeId,
                    AssigneePrincipalId = @AssigneePrincipalId,
                    UpdatedAt = {TurkeySqlTime.Now},
                    UpdatedBy = @UserId
                WHERE Id = @Id",
                new
                {
                    Id = taskId,
                    Assignee = displayName,
                    AssigneeId = assignee.LegacyUserId,
                    AssigneePrincipalId = assignee.PrincipalId,
                    UserId = userId
                },
                tx);

            var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
            await TaskHistoryWriter.AddFieldChangeAsync(connection, taskId, actor,
                new TaskFieldChange("Assignee", task.Assignee, displayName), tx);

            var updatedTask = await LoadTaskAsync(connection, taskId, tx);
            var previousUserId = task.AssigneeUserId ?? task.AssigneeId;
            var outboxAdopted = await PersonalWorkOutbox.AssignmentAsync(_configuration, connection, tx,
                task.ProductId, taskId, userId, previousUserId, assignee.LegacyUserId, updatedTask?.Revision);
            await tx.CommitAsync();

            return OperationResult<AssigneeChange?>.Success(
                new AssigneeChange(task.ProductId, previousUserId, assignee.LegacyUserId, updatedTask, outboxAdopted));
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    /// <summary>The principal's own name; the name the client sent only when the principal has none.</summary>
    private static string? GetDisplayName(TaskAssignee assignee, AssigneeSelection selection)
    {
        if (assignee.Principal == null)
        {
            return string.Empty;
        }

        return string.IsNullOrWhiteSpace(assignee.DisplayName) ? selection.Name?.Trim() : assignee.DisplayName;
    }

    private static bool IsAssignedTo(TaskFieldSnapshot task, TaskAssignee assignee, string? displayName)
        => task.AssigneePrincipalId == assignee.PrincipalId
            && task.AssigneeId == assignee.LegacyUserId
            && string.Equals(task.Assignee, displayName, StringComparison.Ordinal);

    private async Task PublishTaskUpdatedAsync(DbConnection connection, TaskFieldSnapshot task)
    {
        try
        {
            var updatedEvent = await TaskFieldUpdatedEvent.BuildAsync(connection, task);
            await _realtime.Clients.Group(SignalRGroupNames.Product(task.ProductId))
                .SendAsync("TaskUpdated", updatedEvent);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Failed to publish TaskUpdated realtime event for task {TaskId}.", FailureCode.Of(ex), task.Id);
        }
    }

    private static Task<ProductColumnRow?> GetProductColumnAsync(DbConnection connection, int productId, int productColumnId)
    {
        return connection.QueryFirstOrDefaultAsync<ProductColumnRow>(@"
            SELECT
                Id,
                ProductId,
                ColumnLabel,
                Status
            FROM ProductColumns
            WHERE Id = @Id
              AND ProductId = @ProductId
              AND (IsDeleted = 0 OR IsDeleted IS NULL)",
            new
            {
                Id = productColumnId,
                ProductId = productId
            });
    }

    private sealed class ProductColumnRow
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string? ColumnLabel { get; set; }
        public string? Status { get; set; }
    }

    private sealed record AssigneeChange(
        int ProductId,
        int? PreviousUserId,
        int? NewUserId,
        TaskFieldSnapshot? UpdatedTask,
        bool OutboxAdopted);
}
