using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Authorization;

public static class TaskAccessPolicy
{
    private static readonly string[] AllowedRoles =
    {
        "cto", "product-owner", "project-manager", "business-analyst",
        "software-developer", "frontend-developer", "backend-developer", "fullstack-developer",
        "qa-engineer", "ui-ux-designer", "devops-engineer", "scrum-master", "mobile-developer", "data-scientist",
        "admin", "owner", "developer", "member", "user"
    };

    public static async Task<bool> HasProductAccessAsync(DbConnection connection, int productId, int userId, CancellationToken cancellationToken = default, DbTransaction? transaction = null)
    {
        if (productId <= 0 || userId <= 0)
            return false;
        if (transaction != null)
            await AccessRowLocks.HoldAsync(transaction, productId, userId, cancellationToken);
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Products p WHERE p.ID = @ProductId AND " + ProductReadPredicate + @"
            ) THEN 1 ELSE 0 END AS bit)",
            new { ProductId = productId, UserId = userId, AllowedRoles }, transaction, cancellationToken: cancellationToken));
    }

    // The single-task and batch paths share this predicate and this task query.
    // Add future object-read rules here, never only to one caller.
    private static readonly string ProductReadPredicate = ProductMembershipAccess.EligibleMemberPredicate + @" AND (
                    p.Owner_User_ID = @UserId OR p.Manager_User_ID = @UserId OR EXISTS (
                        SELECT 1 FROM dbo.Product_Users pu
                        LEFT JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
                        WHERE pu.Product_ID = p.ID AND pu.User_ID = @UserId
                          AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
                          AND ISNULL(pu.Status, 1) = 1
                          AND ((pu.RoleId IS NOT NULL AND pr.IsActive = 1) OR pu.RoleId IS NULL)
                          AND LOWER(REPLACE(REPLACE(LTRIM(RTRIM(
                              CASE WHEN pu.RoleId IS NOT NULL THEN pr.""key"" ELSE pu.Role END
                          )), '_', '-'), ' ', '-')) IN @AllowedRoles
                    )
                )";
    public const int ReadBatchSize = 256; // 256 IDs + product/user + role parameters, well below SQL Server's 2100.
    // Reuse the exact policy inside bounded dashboard SQL; never substitute a client role/capability.
    internal static string ScopedReadPredicate => ProductReadPredicate;
    internal static string[] ScopedReadRoles => AllowedRoles;

    public static async Task<IReadOnlySet<int>> GetReadableTaskIdsAsync(
        DbConnection connection, int? productId, int userId, IEnumerable<int> taskIds,
        CancellationToken cancellationToken = default)
    {
        var result = new HashSet<int>();
        if (userId <= 0 || productId is <= 0)
            return result;
        foreach (var batch in taskIds.Where(id => id > 0).Distinct().Chunk(ReadBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await connection.QueryAsync<int>(new CommandDefinition(@"
                SELECT t.Id FROM dbo.Tasks t
                INNER JOIN dbo.Products p ON p.ID = t.ProductId
                WHERE t.Id IN @TaskIds AND (@ProductId IS NULL OR t.ProductId = @ProductId)
                  AND (t.IsDeleted = 0 OR t.IsDeleted IS NULL)
                  AND " + ProductReadPredicate,
                new { ProductId = productId, UserId = userId, TaskIds = batch, AllowedRoles },
                cancellationToken: cancellationToken));
            result.UnionWith(rows);
        }
        return result;
    }
}
