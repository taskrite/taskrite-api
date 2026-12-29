using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Tasks;

// Full task update.
public sealed partial class TaskCommandService
{
    public async Task<OperationResult<SuccessResponseDto>> UpdateTaskAsync(int taskId, UpdateTaskRequest request, int userId)
    {
        try
        {
            var incomplete = CheckRequiredFields<SuccessResponseDto>(request.Title, request.ProductColumnId, userId);
            if (incomplete != null)
            {
                return incomplete;
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var productId = await GetTaskProductIdAsync(connection, taskId);
            if (productId == null)
            {
                return OperationResult<SuccessResponseDto>.NotFound();
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden();
            }

            if (!await TaskWriteAuthorization.CanEditAsync(connection, taskId, productId.Value, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden();
            }

            if (!await TaskSprintLookup.SprintsBelongToProductAsync(connection, request.SprintIds, productId.Value))
            {
                return OperationResult<SuccessResponseDto>.Validation("Invalid sprint selection");
            }

            var current = await LoadCurrentTaskAsync(connection, taskId, request.ProductColumnId!.Value);
            if (current == null)
            {
                return OperationResult<SuccessResponseDto>.NotFound();
            }

            var currentSprintNames = await LoadSprintNamesAsync(connection, taskId);

            if (LinksNewBranch(current, request) && !await HasActiveGitLabIntegrationAsync(connection, productId.Value))
            {
                return OperationResult<SuccessResponseDto>.Validation("A branch cannot be linked without a GitLab connection.");
            }

            var update = new TaskUpdate(taskId, productId.Value, userId, request, current, currentSprintNames);
            var result = await SaveUpdateAsync(connection, update);
            if (!result.Succeeded)
            {
                return result.ErrorType == OperationErrorType.Conflict
                    ? OperationResult<SuccessResponseDto>.Conflict(result.Message)
                    : OperationResult<SuccessResponseDto>.Validation(result.Message!);
            }

            var saved = result.Value!;
            await PublishTaskUpdatedAsync(update, saved);
            await NotifyTaskUpdatedAsync(connection, update, saved);

            return OperationResult<SuccessResponseDto>.Success(new SuccessResponseDto
            {
                Message = "Task updated",
                Success = true,
                SprintRevision = saved.SprintRevision,
                Revision = saved.Revision,
                Task = TaskConcurrency.Enabled(_configuration) ? saved.UpdatedEvent : null
            });
        }
        catch (NotificationOutboxUnavailableException) { return OperationResult<SuccessResponseDto>.ServiceUnavailable("Notification outbox unavailable."); }
        catch (TaskConcurrencyException ex) { return TaskConcurrency.Failure<SuccessResponseDto>(ex); }
        catch (DbException) when (TaskConcurrency.Enabled(_configuration)) { return OperationResult<SuccessResponseDto>.ServiceUnavailable("Task store unavailable."); }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} UpdateTask failed. TaskId={TaskId}, UserId={UserId}", FailureCode.Of(ex), taskId, userId);
            return OperationResult<SuccessResponseDto>.Unexpected("Could not update the task");
        }
    }

    private static Task<OldTaskSnapshotDto?> LoadCurrentTaskAsync(DbConnection connection, int taskId, int newColumnId)
    {
        return connection.QueryFirstOrDefaultAsync<OldTaskSnapshotDto>(@"
            SELECT
                t.Title,
                t.Description,
                t.ProductColumnId,
                pc.ColumnLabel,
                npc.ColumnLabel AS NewColumnLabel,
                t.Priority,
                t.Assignee,
                t.AssigneeId,
                t.AssigneePrincipalId,
                t.DueDate,
                t.Tags,
                t.StoryPoints,
                t.BacklogOrder,
                t.BranchName
            FROM Tasks t
            LEFT JOIN ProductColumns pc ON pc.Id = t.ProductColumnId
            LEFT JOIN ProductColumns npc ON npc.Id = @npcId
            WHERE t.Id = @Id AND t.IsDeleted = 0",
            new { Id = taskId, npcId = newColumnId });
    }

    private static async Task<IReadOnlyList<string>> LoadSprintNamesAsync(DbConnection connection, int taskId)
    {
        return (await connection.QueryAsync<string>(@"
            SELECT ts.Name
            FROM TaskSprintAssignments tsa
            INNER JOIN TaskSprints ts ON ts.Id = tsa.SprintId AND ts.IsDeleted = 0
            WHERE tsa.TaskId = @TaskId
              AND tsa.IsDeleted = 0
            ORDER BY ts.Id",
            new { TaskId = taskId })).ToList();
    }

    private static bool LinksNewBranch(OldTaskSnapshotDto current, UpdateTaskRequest request)
    {
        var requestedBranch = TaskFieldChanges.NormalizeBranch(request.BranchName);
        return requestedBranch != null && requestedBranch != TaskFieldChanges.NormalizeBranch(current.BranchName);
    }

    private static async Task<bool> HasActiveGitLabIntegrationAsync(DbConnection connection, int productId)
    {
        const string query = @"
            SELECT COUNT(1)
            FROM dbo.Product_Git_Integrations
            WHERE ProductId = @ProductId
              AND Provider = 'gitlab'
              AND IsActive = 1
              AND NULLIF(PersonalAccessToken, '') IS NOT NULL";

        return await connection.ExecuteScalarAsync<int>(query, new { ProductId = productId }) > 0;
    }

    /// <summary>Writes the task row, sprint membership, history and the outbox message in one transaction.</summary>
    private async Task<OperationResult<SavedTaskUpdate>> SaveUpdateAsync(DbConnection connection, TaskUpdate update)
    {
        await using var dbTx = await connection.BeginTransactionAsync();
        var tx = dbTx;

        try
        {
            if (!await TaskColumnLock.TakeAsync(connection, tx, update.Request.ProductColumnId!.Value, update.ProductId))
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<SavedTaskUpdate>.Validation("Invalid column selection");
            }

            await TaskConcurrency.ArmAsync(_configuration, connection, tx, update.TaskId, update.UserId, update.Request.ExpectedRevision);
            var previousAssigneeUserId = await LockAndReadAssigneeUserIdAsync(connection, tx, update.TaskId);

            var resolved = await TaskAssigneeResolver.ResolveWithUserFallbackAsync(connection, tx, update.ProductId,
                new AssigneeSelection(update.Request.AssigneePrincipalId, update.Request.AssigneeId, update.Request.Assignee));
            if (!resolved.Succeeded)
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<SavedTaskUpdate>.Validation(resolved.Message!);
            }

            var assignee = resolved.Value!;
            await UpdateTaskRowAsync(connection, tx, update, assignee);

            var sprintConflict = await ReplaceSprintsAsync(connection, tx, update);
            if (sprintConflict != null)
            {
                await TaskConcurrency.RollbackAsync(tx);
                return OperationResult<SavedTaskUpdate>.Conflict(sprintConflict);
            }

            await AddUpdateHistoryAsync(connection, tx, update);

            var sprintIds = (await connection.QueryAsync<int>(@"
                SELECT SprintId FROM TaskSprintAssignments
                WHERE TaskId = @TaskId AND IsDeleted = 0 ORDER BY SprintId",
                new { update.TaskId }, tx)).ToList();
            var sprintRevision = await connection.ExecuteScalarAsync<long>(
                "SELECT SprintRevision FROM Tasks WHERE Id = @TaskId", new { update.TaskId }, tx);
            var revision = await TaskConcurrency.ReadAsync(_configuration, connection, update.TaskId, tx);
            var updatedEvent = TaskUpdatedEvent.Build(update.TaskId, update.ProductId, update.Request, assignee, sprintIds, sprintRevision, revision);

            var outboxAdopted = await PersonalWorkOutbox.AssignmentAsync(_configuration, connection, tx,
                update.ProductId, update.TaskId, update.UserId, previousAssigneeUserId, assignee.LegacyUserId, revision);
            await tx.CommitAsync();

            return OperationResult<SavedTaskUpdate>.Success(new SavedTaskUpdate(
                updatedEvent, sprintRevision, revision, previousAssigneeUserId, assignee.LegacyUserId, outboxAdopted));
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    private static async Task<int?> LockAndReadAssigneeUserIdAsync(DbConnection connection, DbTransaction tx, int taskId)
    {
        // Locked before it is read, so that the principal belongs to the assignee this update replaces.
        await TaskRowLock.TakeAsync(connection, tx, taskId);
        return await connection.QuerySingleOrDefaultAsync<int?>(@"
            SELECT CASE WHEN p.Principal_Type='AGENT' THEN NULL ELSE COALESCE(p.User_ID,t.AssigneeId) END
            FROM Tasks t
            LEFT JOIN Principals p ON p.ID=t.AssigneePrincipalId
            WHERE t.Id=@taskId AND t.IsDeleted=0",
            new { taskId }, tx);
    }

    private static Task UpdateTaskRowAsync(DbConnection connection, DbTransaction tx, TaskUpdate update, TaskAssignee assignee)
    {
        var request = update.Request;
        return connection.ExecuteAsync($@"
            UPDATE Tasks
            SET
                Title = @Title,
                Description = @Description,
                ProductColumnId = @ProductColumnId,
                Priority = @Priority,
                Assignee = @Assignee,
                AssigneeId = @AssigneeId,
                AssigneePrincipalId = @AssigneePrincipalId,
                DueDate = CAST(@DueDate AS datetime2),
                Tags = @Tags,
                StoryPoints = @StoryPoints,
                BacklogOrder = @BacklogOrder,
                BranchName = @BranchName,
                CompletionAt =
                    CASE
                        WHEN EXISTS (
                            SELECT 1
                            FROM ProductColumns pc
                            WHERE pc.Id = @ProductColumnId
                              AND pc.Status = 'done'
                              AND (pc.IsDeleted = 0 OR pc.IsDeleted IS NULL)
                        )
                        THEN {TurkeySqlTime.Now}
                        ELSE NULL
                    END,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @Id",
            new
            {
                Id = update.TaskId,
                request.Title,
                Description = request.Description ?? "",
                request.ProductColumnId,
                Priority = request.Priority ?? TaskFieldChanges.DefaultPriority,
                Assignee = assignee.DisplayName,
                AssigneePrincipalId = assignee.PrincipalId,
                AssigneeId = assignee.LegacyUserId,
                request.DueDate,
                Tags = TaskFieldChanges.SerializeTags(request.Tags),
                request.StoryPoints,
                request.BacklogOrder,
                BranchName = TaskFieldChanges.NormalizeBranch(request.BranchName),
                update.UserId
            },
            tx);
    }

    /// <summary>Makes the requested sprints the task's sprints. A request without a sprint list leaves them alone.</summary>
    /// <returns>The conflict message when the caller's sprint revision is missing or stale; otherwise null.</returns>
    private static async Task<string?> ReplaceSprintsAsync(DbConnection connection, DbTransaction tx, TaskUpdate update)
    {
        var request = update.Request;
        if (request.SprintIds == null)
        {
            return null;
        }

        if (!request.ExpectedSprintRevision.HasValue || request.ExpectedSprintRevision < 0)
        {
            return "Sprint revision is required";
        }

        var revisionUpdated = await connection.ExecuteAsync(@"
            UPDATE Tasks SET SprintRevision = SprintRevision + 1
            WHERE Id = @TaskId AND IsDeleted = 0 AND SprintRevision = @ExpectedSprintRevision",
            new { update.TaskId, request.ExpectedSprintRevision }, tx);
        if (revisionUpdated != 1)
        {
            return "Sprint membership changed; reload and try again";
        }

        await connection.ExecuteAsync($@"
            UPDATE TaskSprintAssignments
            SET IsDeleted = 1,
                DeletedAt = {TurkeySqlTime.Now},
                DeletedBy = @UserId
            WHERE TaskId = @TaskId
              AND IsDeleted = 0 AND SprintId NOT IN @PlanningSprintIds",
            new { update.TaskId, update.UserId, PlanningSprintIds = request.SprintIds },
            tx);

        foreach (var sprintId in request.SprintIds.Distinct())
        {
            await connection.ExecuteAsync($@"
                INSERT INTO TaskSprintAssignments
                (TaskId, SprintId, AddedAt, AddedBy, IsDeleted)
                SELECT @TaskId, @SprintId, SYSUTCDATETIME(), @UserId, 0
                WHERE NOT EXISTS(SELECT 1 FROM dbo.TaskSprintAssignments{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE TaskId=@TaskId AND SprintId=@SprintId AND IsDeleted=0)",
                new { update.TaskId, SprintId = sprintId, update.UserId },
                tx);
        }

        return null;
    }

    private static async Task AddUpdateHistoryAsync(DbConnection connection, DbTransaction tx, TaskUpdate update)
    {
        var actor = await TaskHistoryWriter.GetActorAsync(connection, update.UserId, tx);
        foreach (var change in TaskFieldChanges.Between(update.Current, update.Request))
        {
            await TaskHistoryWriter.AddFieldChangeAsync(connection, update.TaskId, actor, change, tx);
        }

        if (update.Request.SprintIds == null)
        {
            return;
        }

        var newSprintNames = await connection.QueryAsync<string>(@"
            SELECT Name
            FROM TaskSprints
            WHERE Id IN @SprintIds
              AND IsDeleted = 0
            ORDER BY Id",
            new { SprintIds = update.Request.SprintIds.Distinct().ToList() },
            tx);

        var oldNames = string.Join(", ", update.CurrentSprintNames);
        var newNames = string.Join(", ", newSprintNames);
        if (oldNames != newNames)
        {
            await TaskHistoryWriter.AddFieldChangeAsync(connection, update.TaskId, actor,
                new TaskFieldChange("Sprint", oldNames, newNames, "Task sprint memberships updated"), tx);
        }
    }

    private async Task PublishTaskUpdatedAsync(TaskUpdate update, SavedTaskUpdate saved)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(update.ProductId)).SendAsync("TaskUpdated", saved.UpdatedEvent);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Failed to publish TaskUpdated realtime event for task {TaskId}.", FailureCode.Of(ex), update.TaskId);
        }
    }

    private async Task NotifyTaskUpdatedAsync(DbConnection connection, TaskUpdate update, SavedTaskUpdate saved)
    {
        if (!saved.OutboxAdopted)
            await PersonalWorkNotifications.AssignmentCommittedAsync(connection, _notifications, _logger, update.ProductId, update.TaskId, update.UserId, saved.PreviousAssigneeUserId, saved.AssigneeUserId);
        if (update.Current.ProductColumnId != update.Request.ProductColumnId)
            await TaskWatcherNotifications.NotifyAsync(connection, _notifications, _logger, update.TaskId, update.UserId, TaskWatcherNotifications.MovedKind);
    }

    /// <summary>An authorized and validated update, with the task as it was before the transaction.</summary>
    private sealed record TaskUpdate(
        int TaskId,
        int ProductId,
        int UserId,
        UpdateTaskRequest Request,
        OldTaskSnapshotDto Current,
        IReadOnlyList<string> CurrentSprintNames);

    private sealed record SavedTaskUpdate(
        object UpdatedEvent,
        long SprintRevision,
        string? Revision,
        int? PreviousAssigneeUserId,
        int? AssigneeUserId,
        bool OutboxAdopted);
}
