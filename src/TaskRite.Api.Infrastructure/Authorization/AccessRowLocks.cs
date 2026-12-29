using System.Data;
using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Authorization;

/// <summary>
/// Keeps the rows an access decision rests on unchanged until the transaction ends. SQL Server does this itself in the
/// Serializable transactions of <see cref="DbConnectionExtensions.BeginLockingTransactionAsync"/>; PostgreSQL needs
/// the shared row locks written out.
/// </summary>
internal static class AccessRowLocks
{
    public static async Task HoldAsync(DbTransaction transaction, int productId, int userId, CancellationToken ct = default)
    {
        var connection = transaction.Connection ?? throw new InvalidOperationException("The transaction has ended.");
        if (connection.Dialect().Provider != DatabaseProvider.PostgreSql)
            return;
        // A report on one snapshot changes nothing, and a row lock would fail it (40001) when an access row changes meanwhile.
        if (transaction.IsolationLevel == IsolationLevel.RepeatableRead)
            return;
        // Always in this order, so that two decisions cannot block each other.
        await connection.ExecuteAsync(new CommandDefinition("""
            SELECT 1 FROM dbo.Products WHERE ID=@productId FOR SHARE;
            SELECT 1 FROM dbo.Product_Users WHERE Product_ID=@productId AND User_ID=@userId ORDER BY ID FOR SHARE;
            SELECT 1 FROM dbo.Product_User_Permissions WHERE Product_ID=@productId AND User_ID=@userId ORDER BY ID FOR SHARE;
            SELECT 1 FROM dbo.Users WHERE ID=@userId FOR SHARE;
            """, new { productId, userId }, transaction, cancellationToken: ct));
    }
}
