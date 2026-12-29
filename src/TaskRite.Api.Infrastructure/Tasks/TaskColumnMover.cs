using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

internal sealed record BoardColumn(int Id, string? ColumnLabel, string? Status)
{
    public bool IsDone => string.Equals(Status?.Trim(), "done", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Moves every task of a board column to another column of the same product, with what moving a single task does:
/// edit permission, revision, completion date, history and position.
/// </summary>
internal sealed class TaskColumnMover(IConfiguration configuration, DbConnection connection, DbTransaction tx, int productId, int userId)
{
    /// <summary>The live tasks of a column in board order, locked until the transaction ends.</summary>
    public async Task<IReadOnlyList<int>> LockTasksAsync(int columnId, CancellationToken cancellationToken)
    {
        await TaskOrderingSchema.EnsureAsync(connection, tx, cancellationToken);
        // The board shows tasks that were arranged by hand first and the others in list order.
        var byRank = TaskOrderingSchema.Available ? "CASE WHEN tor_board.Rank IS NULL THEN 1 ELSE 0 END, tor_board.Rank, " : "";
        var d = connection.Dialect();
        await connection.ExecuteAsync(new CommandDefinition($@"
            SELECT Id FROM dbo.Tasks{d.Hint("UPDLOCK,HOLDLOCK")}
            WHERE ProductId = @productId AND ProductColumnId = @columnId AND IsDeleted = 0
            ORDER BY Id{d.ForUpdate()}",
            new { productId, columnId }, tx, cancellationToken: cancellationToken));
        return (await connection.QueryAsync<int>(new CommandDefinition(@"
            SELECT t.Id
            FROM dbo.Tasks t" + TaskOrderingSchema.Joins() + @"
            WHERE t.ProductId = @productId AND t.ProductColumnId = @columnId AND t.IsDeleted = 0
            ORDER BY " + byRank + TaskOrderingSchema.BacklogOrderExpression() + ", t.UpdatedAt DESC, t.Id DESC",
            new { productId, columnId }, tx, cancellationToken: cancellationToken))).ToList();
    }

    public async Task<bool> CanMoveAsync(IReadOnlyList<int> taskIds, CancellationToken cancellationToken)
    {
        foreach (var taskId in taskIds)
            if (!await TaskWriteAuthorization.CanEditAsync(connection, taskId, productId, userId, cancellationToken, tx))
                return false;
        return true;
    }

    /// <summary>Appends the tasks, in the given order, to the end of the target column.</summary>
    /// <returns>The new board positions in the target column; empty when manual ordering is not installed.</returns>
    public async Task<IReadOnlyList<TaskOrderRankDto>> MoveAsync(
        IReadOnlyList<int> taskIds, BoardColumn source, BoardColumn target, CancellationToken cancellationToken)
    {
        if (TaskConcurrency.Enabled(configuration) && !await TaskConcurrency.CheckSchemaAsync(connection, cancellationToken, tx))
            throw new TaskConcurrencyException(503, "task_concurrency_schema_unavailable");

        var tasksInTarget = await LockTasksAsync(target.Id, cancellationToken);
        var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
        var change = new TaskFieldChange("ProductColumn", source.ColumnLabel, target.ColumnLabel);
        foreach (var taskId in taskIds)
        {
            await SaveColumnAsync(taskId, source, target, cancellationToken);
            await TaskHistoryWriter.AddFieldChangeAsync(connection, taskId, actor, change, tx);
        }

        if (!TaskOrderingSchema.Available)
            return [];
        var ranks = TaskOrderingService.BuildRanks([.. tasksInTarget, .. taskIds], offset: 0);
        await TaskOrderRankStore.SaveAsync(connection, tx, productId, TaskOrderScopes.Board, ranks, userId, cancellationToken);
        return ranks;
    }

    // One statement per task: the revision guard of the database accepts no other write.
    private async Task SaveColumnAsync(int taskId, BoardColumn source, BoardColumn target, CancellationToken cancellationToken)
    {
        if (TaskConcurrency.Enabled(configuration))
        {
            var version = await connection.ExecuteScalarAsync<byte[]>(new CommandDefinition(
                "SELECT ConcurrencyVersion FROM dbo.Tasks WHERE Id = @taskId", new { taskId }, tx, cancellationToken: cancellationToken));
            await TaskConcurrency.AllowWriteAsync(connection, tx, taskId, version!);
        }

        // A task that was already completed keeps its date; it was not completed by removing the column.
        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Tasks
            SET ProductColumnId = @TargetId,
                CompletionAt = CASE
                    WHEN @TargetDone = 0 THEN NULL
                    WHEN @SourceDone = 1 THEN ISNULL(CompletionAt, {TurkeySqlTime.Now})
                    ELSE {TurkeySqlTime.Now} END,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @TaskId",
            new { TaskId = taskId, TargetId = target.Id, TargetDone = target.IsDone, SourceDone = source.IsDone, UserId = userId },
            tx, cancellationToken: cancellationToken));
    }
}
