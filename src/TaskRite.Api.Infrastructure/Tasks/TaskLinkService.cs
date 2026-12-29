using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Links between tasks of one product: dependencies ("blocked by") here, "relates to" links in the other part.</summary>
public sealed partial class TaskLinkService : ITaskLinkService
{
    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskLinkService> _logger;

    public TaskLinkService(IConfiguration configuration, ILogger<TaskLinkService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<TaskDependenciesDto>> GetDependenciesAsync(int taskId, int userId)
    {
        if (userId <= 0)
            return OperationResult<TaskDependenciesDto>.Unauthorized("Invalid token");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            var productId = await TaskWriteAuthorization.GetActiveTaskProductIdAsync(connection, taskId, CancellationToken.None);
            if (!productId.HasValue)
                return OperationResult<TaskDependenciesDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
                return OperationResult<TaskDependenciesDto>.Forbidden();
            return OperationResult<TaskDependenciesDto>.Success(await LoadLinksAsync(connection, null, taskId));
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load dependencies for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskDependenciesDto>.Unexpected("Could not load dependencies.");
        }
    }

    public async Task<OperationResult<TaskDependenciesDto>> AddDependencyAsync(int taskId, int userId, AddTaskDependencyRequest? request)
    {
        if (userId <= 0)
            return OperationResult<TaskDependenciesDto>.Unauthorized("Invalid token");
        var blockingTaskId = request?.BlockingTaskId ?? 0;
        if (blockingTaskId <= 0)
            return OperationResult<TaskDependenciesDto>.Validation("Select a blocking task.");
        if (blockingTaskId == taskId)
            return OperationResult<TaskDependenciesDto>.Validation("A task cannot block itself.");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await using var dbTx = await connection.BeginLockingTransactionAsync();
            var tx = dbTx;
            var productByTaskId = await LockTaskPairAsync(connection, tx, taskId, blockingTaskId);
            if (!productByTaskId.TryGetValue(taskId, out var productId))
                return OperationResult<TaskDependenciesDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, transaction: tx)
                || !await TaskWriteAuthorization.CanEditAsync(connection, taskId, productId, userId, tx: tx))
                return OperationResult<TaskDependenciesDto>.Forbidden();
            if (!productByTaskId.TryGetValue(blockingTaskId, out var blockingProductId) || blockingProductId != productId)
                return OperationResult<TaskDependenciesDto>.Validation("The blocking task must be in the same product.");

            // Two links between different tasks can close a cycle together, so a product's links are added one at a time.
            if (!await tx.LockAsync($"TaskRite:TaskDependencies:{productId}", TimeSpan.FromSeconds(10)))
                return OperationResult<TaskDependenciesDto>.Unexpected("Could not add the dependency.");
            // Adding "blocking -> task" closes a cycle when the task already (transitively) blocks the blocking task.
            var (with, option) = connection.Dialect().Provider == DatabaseProvider.PostgreSql
                ? ("WITH RECURSIVE", "")
                : ("WITH", "OPTION (MAXRECURSION 50)");
            var createsCycle = await connection.ExecuteScalarAsync<bool>($@"
                {with} chain AS (
                    SELECT BlockedTaskId AS TaskId, 1 AS Depth FROM dbo.TaskDependencies WHERE BlockingTaskId = @taskId
                    UNION ALL
                    SELECT d.BlockedTaskId, c.Depth + 1 FROM dbo.TaskDependencies d INNER JOIN chain c ON d.BlockingTaskId = c.TaskId WHERE c.Depth < 50
                )
                SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM chain WHERE TaskId = @blockingTaskId) THEN 1 ELSE 0 END AS bit)
                {option}", new { taskId, blockingTaskId }, tx);
            if (createsCycle)
                return OperationResult<TaskDependenciesDto>.Validation("This dependency would create a cycle.");

            var inserted = await connection.ExecuteAsync(@"
                INSERT INTO dbo.TaskDependencies (ProductId, BlockingTaskId, BlockedTaskId, CreatedBy)
                SELECT @productId, @blockingTaskId, @taskId, @userId
                WHERE NOT EXISTS (SELECT 1 FROM dbo.TaskDependencies WHERE BlockingTaskId = @blockingTaskId AND BlockedTaskId = @taskId)", new { productId, blockingTaskId, taskId, userId }, tx);
            if (inserted > 0)
                await TaskHistoryWriter.AddFieldChangesAsync(connection, tx, taskId, userId, [new("BlockedBy", null, blockingTaskId.ToString())]);
            var result = await LoadLinksAsync(connection, tx, taskId);
            await tx.CommitAsync();
            return OperationResult<TaskDependenciesDto>.Success(result);
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to add dependency for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskDependenciesDto>.Unexpected("Could not add the dependency.");
        }
    }

    public async Task<OperationResult<TaskDependenciesDto>> RemoveDependencyAsync(int taskId, int blockingTaskId, int userId)
    {
        if (userId <= 0)
            return OperationResult<TaskDependenciesDto>.Unauthorized("Invalid token");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await using var dbTx = await connection.BeginTransactionAsync();
            var tx = dbTx;
            var productId = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT ProductId FROM dbo.Tasks WHERE Id = @taskId AND IsDeleted = 0", new { taskId }, tx);
            if (!productId.HasValue)
                return OperationResult<TaskDependenciesDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId, transaction: tx)
                || !await TaskWriteAuthorization.CanEditAsync(connection, taskId, productId.Value, userId, tx: tx))
                return OperationResult<TaskDependenciesDto>.Forbidden();
            var removed = await connection.ExecuteAsync(
                "DELETE FROM dbo.TaskDependencies WHERE BlockedTaskId = @taskId AND BlockingTaskId = @blockingTaskId",
                new { taskId, blockingTaskId }, tx);
            if (removed > 0)
                await TaskHistoryWriter.AddFieldChangesAsync(connection, tx, taskId, userId, [new("BlockedBy", blockingTaskId.ToString(), null)]);
            var result = await LoadLinksAsync(connection, tx, taskId);
            await tx.CommitAsync();
            return OperationResult<TaskDependenciesDto>.Success(result);
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to remove dependency for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskDependenciesDto>.Unexpected("Could not remove the dependency.");
        }
    }

    /// <summary>Locks both ends of a link, in the order of their ids, and returns the product of each live one.</summary>
    private static async Task<Dictionary<int, int>> LockTaskPairAsync(DbConnection connection, DbTransaction tx, int taskId, int otherTaskId)
    {
        var d = connection.Dialect();
        return (await connection.QueryAsync<(int Id, int ProductId)>(
            $"SELECT Id, ProductId FROM dbo.Tasks{d.Hint("UPDLOCK,HOLDLOCK")} WHERE Id IN (@taskId, @otherTaskId) AND IsDeleted = 0 ORDER BY Id{d.ForUpdate()}",
            new { taskId, otherTaskId }, tx)).ToDictionary(task => task.Id, task => task.ProductId);
    }

    private static async Task<TaskDependenciesDto> LoadLinksAsync(DbConnection connection, DbTransaction? tx, int taskId)
    {
        const string select = @"
            SELECT other.Id, other.Title, other.TaskType, pc.Status AS ColumnStatus, COALESCE(pc.ColumnLabel, pc.ColumnName) AS ColumnLabel,
                   CAST(CASE WHEN LOWER(LTRIM(RTRIM(ISNULL(pc.Status, '')))) = 'done' THEN 1 ELSE 0 END AS bit) AS IsDone
            FROM dbo.TaskDependencies d
            INNER JOIN dbo.Tasks other ON other.Id = d.{0} AND other.IsDeleted = 0
            LEFT JOIN dbo.ProductColumns pc ON pc.Id = other.ProductColumnId
            WHERE d.{1} = @taskId
            ORDER BY other.Id;";
        using var grid = await connection.QueryMultipleAsync(
            string.Format(select, "BlockingTaskId", "BlockedTaskId") + string.Format(select, "BlockedTaskId", "BlockingTaskId"),
            new { taskId }, tx);
        var result = new TaskDependenciesDto
        {
            BlockedBy = (await grid.ReadAsync<TaskDependencyItemDto>()).ToList(),
            Blocks = (await grid.ReadAsync<TaskDependencyItemDto>()).ToList()
        };
        result.RelatesTo = await LoadRelationsAsync(connection, tx, taskId);
        return result;
    }
}
