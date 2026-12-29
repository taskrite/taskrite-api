using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Authorization;

// Basic product eligibility only. Task editing, chat membership and account administration
// remain separate permissions. NULL legacy Status/IS_DELETED retain their existing meaning.
// A deleted product is only marked, so this predicate is what keeps its data out of reach.
public static class ProductMembershipAccess
{
    public const string EligibleMemberPredicate = @"(p.Status = 1 AND p.Deleted_At IS NULL AND (
        p.Owner_User_ID = @UserId OR p.Manager_User_ID = @UserId OR EXISTS (
            SELECT 1 FROM dbo.Product_Users pu
            LEFT JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
            WHERE pu.Product_ID = p.ID AND pu.User_ID = @UserId
              AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
              AND ISNULL(pu.Status, 1) = 1
              AND (pu.RoleId IS NULL OR pr.IsActive = 1))))";

    /// <summary>Inside a transaction the answer stays true until its end, see <see cref="AccessRowLocks"/>.</summary>
    public static async Task<bool> HasAccessAsync(DbConnection connection, int productId, int userId,
        CancellationToken cancellationToken = default, DbTransaction? transaction = null, int? accountId = null)
    {
        if (productId <= 0 || userId <= 0 || accountId is <= 0)
            return false;
        if (transaction != null)
            await AccessRowLocks.HoldAsync(transaction, productId, userId, cancellationToken);
        // No account-wide owner/admin bypass. A scoped calls address must match the product's account.
        var accountPredicate = accountId.HasValue ? " AND p.AccountId = @AccountId" : "";
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND "
            + EligibleMemberPredicate + accountPredicate + ") THEN 1 ELSE 0 END AS bit)",
            new { ProductId = productId, UserId = userId, AccountId = accountId }, transaction,
            cancellationToken: cancellationToken));
    }
}
