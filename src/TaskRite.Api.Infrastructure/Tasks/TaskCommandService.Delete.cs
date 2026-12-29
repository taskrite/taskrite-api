using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Tasks;

// Task deletion.
public sealed partial class TaskCommandService
{
    public async Task<OperationResult<SuccessResponseDto>> DeleteTaskAsync(int taskId, int userId)
    {
        try
        {
            if (TaskConcurrency.Enabled(_configuration))
                return await DeleteConditionalAsync(taskId, userId, null);
            if (NotificationOutboxStore.Enabled(_configuration))
                return OperationResult<SuccessResponseDto>.ServiceUnavailable("Outbox delete requires task concurrency.");
            if (userId == 0)
            {
                return OperationResult<SuccessResponseDto>.Unauthorized("Invalid token");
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

            if (!await TaskWriteAuthorization.CanDeleteAsync(connection, productId.Value, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden();
            }

            await connection.ExecuteAsync($@"
                UPDATE Tasks
                SET
                    IsDeleted = 1,
                    DeletedAt = {TurkeySqlTime.Now},
                    DeletedBy = @UserId,
                    UpdatedAt = {TurkeySqlTime.Now},
                    UpdatedBy = @UserId
                WHERE Id = @Id",
                new { Id = taskId, UserId = userId });

            var actor = await TaskHistoryWriter.GetActorAsync(connection, userId);
            await TaskHistoryWriter.AddEventAsync(connection, taskId, actor, "Task Deleted", "Task soft deleted");

            try
            {
                await _realtime.Clients.Group(SignalRGroupNames.Product(productId.Value)).SendAsync("TaskDeleted", new { id = taskId });
            }
            catch (Exception ex)
            {
                _logger.LogWarning("FailureType={FailureType} Failed to publish TaskDeleted realtime event for task {TaskId}.", FailureCode.Of(ex), taskId);
            }

            return OperationResult<SuccessResponseDto>.Success(new SuccessResponseDto
            {
                Message = "Task deleted",
                Success = true
            });
        }
        catch
        {
            return OperationResult<SuccessResponseDto>.Conflict("Could not delete the task");
        }
    }

    public Task<OperationResult<SuccessResponseDto>> DeleteTaskAsync(int taskId, int userId, string? expectedRevision)
    {
        if (TaskConcurrency.Enabled(_configuration))
            return DeleteConditionalAsync(taskId, userId, expectedRevision);
        return expectedRevision is null
            ? DeleteTaskAsync(taskId, userId)
            : Task.FromResult(OperationResult<SuccessResponseDto>.ServiceUnavailable("Task concurrency is disabled."));
    }

    /// <summary>Delete used when task concurrency is on: checks the caller's revision and writes everything in one transaction.</summary>
    private async Task<OperationResult<SuccessResponseDto>> DeleteConditionalAsync(int taskId, int userId, string? expectedRevision)
    {
        if (userId == 0)
            return OperationResult<SuccessResponseDto>.Unauthorized();
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await using var tx = connection.BeginTransaction();
            int productId;
            string? revision;
            try
            {
                await TaskConcurrency.ArmAsync(_configuration, connection, tx, taskId, userId, expectedRevision, deleting: true);
                productId = await connection.ExecuteScalarAsync<int>("SELECT ProductId FROM Tasks WHERE Id=@taskId", new { taskId }, tx);
                await connection.ExecuteAsync($@"
                    UPDATE Tasks
                    SET IsDeleted=1,DeletedAt={TurkeySqlTime.Now},DeletedBy=@userId,UpdatedAt={TurkeySqlTime.Now},UpdatedBy=@userId
                    WHERE Id=@taskId AND IsDeleted=0",
                    new { taskId, userId }, tx, commandTimeout: 5);
                // Keep historical relations attached to the soft-deleted task; no child cascade.
                var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
                await TaskHistoryWriter.AddEventAsync(connection, taskId, actor, "Task Deleted", "Task soft deleted", tx);
                revision = await TaskConcurrency.ReadAsync(_configuration, connection, taskId, tx);
                await PersonalWorkOutbox.DeletedAuditAsync(_configuration, connection, tx, productId, taskId, revision);
                await tx.CommitAsync();
            }
            catch
            {
                await TaskConcurrency.RollbackAsync(tx);
                throw;
            }

            try
            {
                await _realtime.Clients.Group(SignalRGroupNames.Product(productId)).SendAsync("TaskDeleted", new { id = taskId, productId, revision, isDeleted = true });
            }
            catch (Exception ex)
            {
                _logger.LogWarning("FailureType={FailureType} Task tombstone realtime publish failed.", FailureCode.Of(ex));
            }

            return OperationResult<SuccessResponseDto>.Success(new() { Success = true, Message = "Task deleted", Revision = revision });
        }
        catch (TaskConcurrencyException ex) { return TaskConcurrency.Failure<SuccessResponseDto>(ex); }
        catch { return OperationResult<SuccessResponseDto>.ServiceUnavailable("Task delete unavailable."); }
    }
}
