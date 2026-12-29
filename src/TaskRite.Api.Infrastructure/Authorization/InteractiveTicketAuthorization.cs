using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Authorization;

// Interactive tickets only. Mailbox ACL and Customer Ticketing are separate.
public static class InteractiveTicketAuthorization
{
    public const string DepartmentPredicate = @"EXISTS (SELECT 1 FROM dbo.Department_Users du JOIN dbo.Departments d ON d.ID=du.Department_ID
        WHERE du.User_ID=@UserId AND du.Is_Deleted=0 AND d.Is_Deleted=0 AND d.Product_ID=st.Product_ID
          AND (d.ID=st.From_Department OR d.ID=st.To_Department))";
    public const string ResourcePredicate = "(st.Created_By=@UserId OR st.Assigned_To=@UserId OR " + DepartmentPredicate + ")";
    public const string ProductPredicate = "EXISTS (SELECT 1 FROM dbo.Products p WHERE p.ID=st.Product_ID AND " + ProductMembershipAccess.EligibleMemberPredicate + ")";
    public const string VisiblePredicate = "st.Is_Deleted=0 AND " + ProductPredicate + " AND " + ResourcePredicate;
    /// <summary>Same rule as <see cref="CanDeleteAsync"/>, for use inside the deleting statement (alias <c>st</c>, @UserId).</summary>
    public const string DeletePredicate = VisiblePredicate + " AND " + DepartmentPredicate;

    public static Task<bool> CanReadAsync(DbConnection connection, int productId, int ticketId, int userId, CancellationToken ct = default)
        => MatchesAsync(VisiblePredicate, connection, null, productId, ticketId, userId, ct);

    /// <summary>Read check inside an open transaction (outbox capture and outbox delivery re-checks).</summary>
    public static Task<bool> CanReadAsync(DbConnection connection, DbTransaction? transaction, int productId, int ticketId, int userId, CancellationToken ct = default)
        => MatchesAsync(VisiblePredicate, connection, transaction, productId, ticketId, userId, ct);

    // Deletion needs department access: creators and assignees may read a ticket without being able to delete it.
    public static Task<bool> CanDeleteAsync(DbConnection connection, int productId, int ticketId, int userId, CancellationToken ct = default)
        => MatchesAsync(DeletePredicate, connection, null, productId, ticketId, userId, ct);

    // Converting a ticket to a task or sharing it in a chat needs department access as well.
    public static Task<bool> CanUseDepartmentScopeAsync(DbConnection connection, int productId, int ticketId, int userId, CancellationToken ct = default)
        => MatchesAsync(DeletePredicate, connection, null, productId, ticketId, userId, ct);

    private static Task<bool> MatchesAsync(string predicate, DbConnection connection, DbTransaction? transaction, int productId, int ticketId, int userId, CancellationToken ct)
    {
        if (productId <= 0 || ticketId <= 0 || userId <= 0)
            return Task.FromResult(false);

        return connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Support_Tickets_Interactive st WHERE st.ID=@TicketId AND st.Product_ID=@ProductId AND "
                + predicate + ") THEN 1 ELSE 0 END AS bit)",
            new { ProductId = productId, TicketId = ticketId, UserId = userId },
            transaction,
            cancellationToken: ct));
    }

    public static async Task<bool> CanAssignAsync(DbConnection connection, int productId, int userId, CancellationToken ct = default)
    {
        if (!await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, ct))
            return false;
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.Products p
                WHERE p.ID = @ProductId AND p.Deleted_At IS NULL
                  AND (p.Owner_User_ID = @UserId OR p.Manager_User_ID = @UserId)
            ) OR EXISTS (
                SELECT 1
                FROM dbo.Product_User_Permissions pup
                INNER JOIN dbo.Product_Users pu
                    ON pu.Product_ID = pup.Product_ID AND pu.User_ID = pup.User_ID
                INNER JOIN dbo.Products product ON product.ID = pup.Product_ID AND product.Deleted_At IS NULL
                WHERE pup.Product_ID = @ProductId
                  AND pup.User_ID = @UserId
                  AND pup.Can_Assign_Support_Tickets = 1
                  AND (pu.IS_DELETED IS NULL OR pu.IS_DELETED = 0)
            ) THEN 1 ELSE 0 END AS bit)", new { ProductId = productId, UserId = userId }, cancellationToken: ct));
    }
}
