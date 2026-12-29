using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Locks live tasks until the transaction ends. A decision that joins other tables locks first and reads afterwards:
/// on PostgreSQL a query that had to wait for a lock still sees the other tables as they were before.
/// </summary>
internal static class TaskRowLock
{
    public static async Task<bool> TakeAsync(DbConnection connection, DbTransaction tx, int taskId, CancellationToken ct = default)
        => (await TakeAsync(connection, tx, [taskId], ct)).Count == 1;

    /// <summary>Always in the order of the ids, so that two writers of the same tasks cannot block each other.</summary>
    /// <returns>The ids of the tasks that exist and are not deleted.</returns>
    public static async Task<IReadOnlyList<int>> TakeAsync(DbConnection connection, DbTransaction tx, IEnumerable<int> taskIds, CancellationToken ct = default)
    {
        var d = connection.Dialect();
        return (await connection.QueryAsync<int>(new CommandDefinition(
            $"SELECT Id FROM dbo.Tasks{d.Hint("UPDLOCK,HOLDLOCK")} WHERE Id IN @taskIds AND IsDeleted=0 ORDER BY Id{d.ForUpdate()}",
            new { taskIds }, tx, cancellationToken: ct))).AsList();
    }
}
