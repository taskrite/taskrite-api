using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Task watchers (migration 0072). Anyone who can see the product may follow or stop following a task; it changes
/// nothing on the task itself, so edit rights are not required and no history entry is written.
/// Before the migration runs, reads report <c>Available = false</c> and writes answer 503.
/// </summary>
public sealed class TaskWatcherService : ITaskWatcherService
{
    internal const string TableExists = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.TaskWatchers', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskWatcherService> _logger;

    public TaskWatcherService(IConfiguration configuration, ILogger<TaskWatcherService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<TaskWatchersDto>> GetWatchersAsync(int taskId, int userId)
    {
        if (userId <= 0)
            return OperationResult<TaskWatchersDto>.Unauthorized("Invalid token");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            var productId = await connection.ExecuteScalarAsync<int?>("SELECT ProductId FROM dbo.Tasks WHERE Id = @taskId AND IsDeleted = 0", new { taskId });
            if (productId is null)
                return OperationResult<TaskWatchersDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
                return OperationResult<TaskWatchersDto>.Forbidden();
            return OperationResult<TaskWatchersDto>.Success(await LoadWatchersAsync(connection, taskId, userId));
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load watchers for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskWatchersDto>.Unexpected("Could not load watchers.");
        }
    }

    public async Task<OperationResult<TaskWatchersDto>> SetWatchingAsync(int taskId, int userId, bool watching)
    {
        if (userId <= 0)
            return OperationResult<TaskWatchersDto>.Unauthorized("Invalid token");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            if (!await connection.ExecuteScalarAsync<bool>(TableExists))
                return OperationResult<TaskWatchersDto>.ServiceUnavailable("Task watching is not enabled yet.");
            var productId = await connection.ExecuteScalarAsync<int?>("SELECT ProductId FROM dbo.Tasks WHERE Id = @taskId AND IsDeleted = 0", new { taskId });
            if (productId is null)
                return OperationResult<TaskWatchersDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
                return OperationResult<TaskWatchersDto>.Forbidden();

            await using var transaction = await connection.BeginTransactionAsync();
            // The task first, as in every change of a task, which reads the watchers afterwards.
            if (!await TaskRowLock.TakeAsync(connection, transaction, taskId))
                return OperationResult<TaskWatchersDto>.NotFound();
            // Both statements are idempotent: watching twice or unwatching a task you do not follow is not an error.
            await connection.ExecuteAsync(watching
                ? @"INSERT INTO dbo.TaskWatchers (TaskId, UserId) SELECT @taskId, @userId
                    WHERE NOT EXISTS (SELECT 1 FROM dbo.TaskWatchers WHERE TaskId = @taskId AND UserId = @userId)"
                : "DELETE FROM dbo.TaskWatchers WHERE TaskId = @taskId AND UserId = @userId",
                new { taskId, userId }, transaction);
            await transaction.CommitAsync();
            return OperationResult<TaskWatchersDto>.Success(await LoadWatchersAsync(connection, taskId, userId));
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to change watching for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskWatchersDto>.Unexpected("Could not change the watch status.");
        }
    }

    private static async Task<TaskWatchersDto> LoadWatchersAsync(DbConnection connection, int taskId, int userId)
    {
        if (!await connection.ExecuteScalarAsync<bool>(TableExists))
            return new TaskWatchersDto();
        // Names come from the user profile, as for comment authors; inactive or deleted users are not listed.
        var watchers = (await connection.QueryAsync<TaskWatcherDto>(@"
            SELECT w.UserId,
                   COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), ''), NULLIF(LTRIM(RTRIM(u.Username)), ''), 'User') AS Name
            FROM dbo.TaskWatchers w
            JOIN dbo.Users u ON u.ID = w.UserId AND u.Is_Active = 1 AND u.Is_Delete = 0
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE w.TaskId = @taskId
            ORDER BY w.CreatedAt, w.UserId", new { taskId })).ToList();
        return new TaskWatchersDto { Available = true, IsWatching = watchers.Any(w => w.UserId == userId), Watchers = watchers };
    }
}
