using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>
/// Extends <see cref="AccessRowLocks"/> by the department places that open a ticket to a user. Take them before the
/// lock of the ticket itself, so that writers always wait for each other in the same order.
/// </summary>
internal static class SupportTicketAccessLocks
{
    public static async Task HoldAsync(DbTransaction transaction, int productId, int userId, CancellationToken cancellationToken)
    {
        await AccessRowLocks.HoldAsync(transaction, productId, userId, cancellationToken);
        await HoldDepartmentsAsync(transaction, productId, userId, cancellationToken);
    }

    /// <summary>For callers that hold the product, the membership and the user already.</summary>
    public static async Task HoldDepartmentsAsync(DbTransaction transaction, int productId, int userId, CancellationToken cancellationToken)
    {
        var connection = transaction.Connection ?? throw new InvalidOperationException("The transaction has ended.");
        if (connection.Dialect().Provider != DatabaseProvider.PostgreSql)
            return;
        await connection.ExecuteAsync(new CommandDefinition("""
            SELECT 1 FROM dbo.Department_Users du JOIN dbo.Departments d ON d.ID=du.Department_ID
            WHERE du.User_ID=@userId AND d.Product_ID=@productId ORDER BY du.ID FOR SHARE
            """, new { productId, userId }, transaction, cancellationToken: cancellationToken));
    }
}
