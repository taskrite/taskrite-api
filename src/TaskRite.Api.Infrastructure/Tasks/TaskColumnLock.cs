using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Keeps the target column of a task from being deleted until the transaction ends. Taken before the task itself is locked,
/// in the order in which deleting a column locks both.
/// </summary>
internal static class TaskColumnLock
{
    /// <returns>False when the column is deleted or belongs to another product.</returns>
    public static async Task<bool> TakeAsync(DbConnection connection, DbTransaction tx, int columnId, int productId, CancellationToken ct = default)
    {
        var d = connection.Dialect();
        return await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            $"SELECT Id FROM dbo.ProductColumns{d.Hint("HOLDLOCK")} WHERE Id=@columnId AND ProductId=@productId AND IsDeleted=0{d.ForShare()}",
            new { columnId, productId }, tx, cancellationToken: ct)) != null;
    }
}
