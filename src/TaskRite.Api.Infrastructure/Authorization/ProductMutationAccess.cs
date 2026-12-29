using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Authorization;

// Call only inside the mutation's short locking transaction (BeginLockingTransactionAsync).
// Shared locks on product, membership, user and task survive until commit.
public static class ProductMutationAccess
{
    public static async Task<bool> AuthorizeAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, bool board = false, CancellationToken cancellationToken = default)
    {
        if (!await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken, transaction))
            return false;
        if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Users WHERE ID=@UserId AND Is_Delete=0 AND Is_Active=1) THEN 1 ELSE 0 END AS bit)",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)))
            return false;
        // Columns inherit the existing task-board role contract; no new broad role or sprint grant is invented.
        return !board || await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, cancellationToken, transaction);
    }
    public static async Task<bool> TaskAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, int? taskId, CancellationToken cancellationToken)
    {
        if (!taskId.HasValue)
            return true;
        if (taskId <= 0 || !await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, cancellationToken, transaction))
            return false;
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            $"SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Tasks WHERE Id=@TaskId AND ProductId=@ProductId AND ISNULL(IsDeleted,0)=0{connection.Dialect().ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new { TaskId = taskId, ProductId = productId }, transaction, cancellationToken: cancellationToken));
    }
}
