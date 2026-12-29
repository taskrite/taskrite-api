using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskNoteService : ITaskNoteService
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskNoteService> _logger;

    public TaskNoteService(IConfiguration configuration, ILogger<TaskNoteService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<TaskNoteResult>> GetNoteAsync(int taskId, int userId)
    {
        try
        {
            if (userId == 0)
            {
                return OperationResult<TaskNoteResult>.Unauthorized("Invalid token");
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var productId = await GetTaskProductIdAsync(connection, taskId);
            if (productId == null)
            {
                return OperationResult<TaskNoteResult>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
            {
                return OperationResult<TaskNoteResult>.Forbidden("You do not have permission for this task");
            }

            var d = _database.Dialect;
            var note = await connection.QueryFirstOrDefaultAsync<TaskNoteResult>(
                $@"
                    SELECT{d.Top("1")}Id, TaskId, Note, CreatedAt, UpdatedAt
                    FROM TaskNotes
                    WHERE TaskId = @TaskId
                      AND (IsDeleted = 0 OR IsDeleted IS NULL)
                    ORDER BY Id DESC{d.Limit("1")}",
                new { TaskId = taskId });

            return OperationResult<TaskNoteResult>.Success(note ?? new TaskNoteResult
            {
                TaskId = taskId,
                Note = string.Empty
            });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load task note for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskNoteResult>.Unexpected("Could not load the task note");
        }
    }

    public async Task<OperationResult<TaskNoteResult>> SaveNoteAsync(int taskId, int userId, SaveTaskNoteRequest request)
    {
        try
        {
            if (userId == 0)
            {
                return OperationResult<TaskNoteResult>.Unauthorized("Invalid token");
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var productId = await GetTaskProductIdAsync(connection, taskId);
            if (productId == null)
            {
                return OperationResult<TaskNoteResult>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
            {
                return OperationResult<TaskNoteResult>.Forbidden("You do not have permission for this task");
            }

            await using var transaction = await connection.BeginTransactionAsync();
            // A task has one note: the second of two parallel first saves must find the note of the other.
            if (!await transaction.LockAsync($"TaskRite:TaskNote:{taskId}", LockTimeout))
                throw new TimeoutException("The task note is busy.");
            var existingId = await connection.ExecuteScalarAsync<int?>(
                @"
                    SELECT MAX(Id)
                    FROM TaskNotes
                    WHERE TaskId = @TaskId
                      AND (IsDeleted = 0 OR IsDeleted IS NULL)",
                new { TaskId = taskId }, transaction);

            var noteText = request?.Note ?? string.Empty;
            if (existingId.HasValue)
            {
                await connection.ExecuteAsync(
                    $@"
                        UPDATE TaskNotes
                        SET Note = @Note,
                            UpdatedBy = @UserId,
                            UpdatedAt = {TurkeySqlTime.Now},
                            IsDeleted = 0
                        WHERE Id = @Id",
                    new
                    {
                        Id = existingId.Value,
                        Note = noteText,
                        UserId = userId
                    }, transaction);
            }
            else
            {
                existingId = await connection.ExecuteScalarAsync<int>(
                    $@"
                        INSERT INTO TaskNotes (TaskId, Note, CreatedBy, CreatedAt, IsDeleted)
                        VALUES (@TaskId, @Note, @UserId, {TurkeySqlTime.Now}, 0){_database.Dialect.ReturnIdentity("Id")}",
                    new
                    {
                        TaskId = taskId,
                        Note = noteText,
                        UserId = userId
                    }, transaction);
            }
            await transaction.CommitAsync();

            var result = await connection.QueryFirstOrDefaultAsync<TaskNoteResult>(
                @"
                    SELECT Id, TaskId, Note, CreatedAt, UpdatedAt
                    FROM TaskNotes
                    WHERE Id = @Id",
                new { Id = existingId.Value });

            return OperationResult<TaskNoteResult>.Success(result ?? new TaskNoteResult
            {
                Id = existingId.Value,
                TaskId = taskId,
                Note = noteText
            });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to save task note for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskNoteResult>.Unexpected("Could not save the task note");
        }
    }

    private static Task<int?> GetTaskProductIdAsync(DbConnection connection, int taskId)
    {
        return connection.QueryFirstOrDefaultAsync<int?>(
            "SELECT ProductId FROM Tasks WHERE Id = @TaskId AND IsDeleted = 0",
            new { TaskId = taskId });
    }
}
