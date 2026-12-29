using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// "Relates to" links (migration 0071). Symmetric and informational: a pair is stored once (smaller id first)
/// and shows on both tasks. It blocks nothing, so the dependency rules (cycles, open blockers) do not apply.
/// Before the migration runs, reads return no relations and writes answer 503.
/// </summary>
public sealed partial class TaskLinkService
{
    private const string RelationsTableExists = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.TaskRelations', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

    public async Task<OperationResult<TaskDependenciesDto>> AddRelationAsync(int taskId, int userId, AddTaskRelationRequest? request)
    {
        if (userId <= 0)
            return OperationResult<TaskDependenciesDto>.Unauthorized("Invalid token");
        var relatedTaskId = request?.RelatedTaskId ?? 0;
        if (TaskRelationRules.ValidatePair(taskId, relatedTaskId) is { } invalid)
            return OperationResult<TaskDependenciesDto>.Validation(invalid);
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await using var dbTx = await connection.BeginLockingTransactionAsync();
            var tx = dbTx;
            if (!await connection.ExecuteScalarAsync<bool>(RelationsTableExists, transaction: tx))
                return OperationResult<TaskDependenciesDto>.ServiceUnavailable("Related tasks are not enabled yet.");
            var productByTaskId = await LockTaskPairAsync(connection, tx, taskId, relatedTaskId);
            if (!productByTaskId.TryGetValue(taskId, out var productId))
                return OperationResult<TaskDependenciesDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, transaction: tx)
                || !await TaskWriteAuthorization.CanEditAsync(connection, taskId, productId, userId, tx: tx))
                return OperationResult<TaskDependenciesDto>.Forbidden();
            if (!productByTaskId.TryGetValue(relatedTaskId, out var relatedProductId) || relatedProductId != productId)
                return OperationResult<TaskDependenciesDto>.Validation("The related task must be in the same product.");

            var (low, high) = TaskRelationRules.OrderPair(taskId, relatedTaskId);
            var inserted = await connection.ExecuteAsync(@"
                INSERT INTO dbo.TaskRelations (ProductId, LowTaskId, HighTaskId, CreatedBy)
                SELECT @productId, @low, @high, @userId
                WHERE NOT EXISTS (SELECT 1 FROM dbo.TaskRelations WHERE LowTaskId = @low AND HighTaskId = @high)",
                new { productId, low, high, userId }, tx);
            if (inserted > 0)
            {
                // Both tasks show the link, so both histories record it.
                await TaskHistoryWriter.AddFieldChangesAsync(connection, tx, taskId, userId, [new("RelatesTo", null, relatedTaskId.ToString())]);
                await TaskHistoryWriter.AddFieldChangesAsync(connection, tx, relatedTaskId, userId, [new("RelatesTo", null, taskId.ToString())]);
            }
            var result = await LoadLinksAsync(connection, tx, taskId);
            await tx.CommitAsync();
            return OperationResult<TaskDependenciesDto>.Success(result);
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to add relation for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskDependenciesDto>.Unexpected("Could not add the relation.");
        }
    }

    public async Task<OperationResult<TaskDependenciesDto>> RemoveRelationAsync(int taskId, int relatedTaskId, int userId)
    {
        if (userId <= 0)
            return OperationResult<TaskDependenciesDto>.Unauthorized("Invalid token");
        if (TaskRelationRules.ValidatePair(taskId, relatedTaskId) is { } invalid)
            return OperationResult<TaskDependenciesDto>.Validation(invalid);
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await using var dbTx = await connection.BeginTransactionAsync();
            var tx = dbTx;
            if (!await connection.ExecuteScalarAsync<bool>(RelationsTableExists, transaction: tx))
                return OperationResult<TaskDependenciesDto>.ServiceUnavailable("Related tasks are not enabled yet.");
            var productId = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT ProductId FROM dbo.Tasks WHERE Id = @taskId AND IsDeleted = 0", new { taskId }, tx);
            if (!productId.HasValue)
                return OperationResult<TaskDependenciesDto>.NotFound();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId, transaction: tx)
                || !await TaskWriteAuthorization.CanEditAsync(connection, taskId, productId.Value, userId, tx: tx))
                return OperationResult<TaskDependenciesDto>.Forbidden();
            var (low, high) = TaskRelationRules.OrderPair(taskId, relatedTaskId);
            var removed = await connection.ExecuteAsync(
                "DELETE FROM dbo.TaskRelations WHERE LowTaskId = @low AND HighTaskId = @high AND ProductId = @productId",
                new { low, high, productId }, tx);
            if (removed > 0)
            {
                await TaskHistoryWriter.AddFieldChangesAsync(connection, tx, taskId, userId, [new("RelatesTo", relatedTaskId.ToString(), null)]);
                var relatedAlive = await connection.ExecuteScalarAsync<bool>(
                    "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Tasks WHERE Id = @relatedTaskId AND IsDeleted = 0) THEN 1 ELSE 0 END AS bit)",
                    new { relatedTaskId }, tx);
                if (relatedAlive)
                    await TaskHistoryWriter.AddFieldChangesAsync(connection, tx, relatedTaskId, userId, [new("RelatesTo", taskId.ToString(), null)]);
            }
            var result = await LoadLinksAsync(connection, tx, taskId);
            await tx.CommitAsync();
            return OperationResult<TaskDependenciesDto>.Success(result);
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to remove relation for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskDependenciesDto>.Unexpected("Could not remove the relation.");
        }
    }

    private static async Task<List<TaskDependencyItemDto>> LoadRelationsAsync(DbConnection connection, DbTransaction? tx, int taskId)
    {
        if (!await connection.ExecuteScalarAsync<bool>(RelationsTableExists, transaction: tx))
            return [];
        return (await connection.QueryAsync<TaskDependencyItemDto>(@"
            SELECT other.Id, other.Title, other.TaskType, pc.Status AS ColumnStatus, COALESCE(pc.ColumnLabel, pc.ColumnName) AS ColumnLabel,
                   CAST(CASE WHEN LOWER(LTRIM(RTRIM(ISNULL(pc.Status, '')))) = 'done' THEN 1 ELSE 0 END AS bit) AS IsDone
            FROM dbo.TaskRelations r
            INNER JOIN dbo.Tasks other ON other.Id = CASE WHEN r.LowTaskId = @taskId THEN r.HighTaskId ELSE r.LowTaskId END AND other.IsDeleted = 0
            LEFT JOIN dbo.ProductColumns pc ON pc.Id = other.ProductColumnId
            WHERE r.LowTaskId = @taskId OR r.HighTaskId = @taskId
            ORDER BY other.Id;", new { taskId }, tx)).ToList();
    }
}
