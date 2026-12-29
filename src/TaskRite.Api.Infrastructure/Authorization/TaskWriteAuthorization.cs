using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Authorization;

// One source for effective discovery AND every existing edit/delete/sprint writer.
// Returned decisions are snapshots, never bearer capabilities.
public static class TaskWriteAuthorization
{
    /// <summary>Product of a non-deleted task, or null when the task does not exist.</summary>
    public static Task<int?> GetActiveTaskProductIdAsync(DbConnection connection, int taskId, CancellationToken cancellationToken)
        => connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            "SELECT ProductId FROM dbo.Tasks WHERE Id = @taskId AND IsDeleted = 0", new { taskId }, cancellationToken: cancellationToken));

    private static readonly string EditSql = $@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.Tasks t
                LEFT JOIN dbo.Principals p ON p.ID = t.AssigneePrincipalId
                WHERE t.Id = @TaskId
                  AND t.ProductId = @ProductId
                  AND t.IsDeleted = 0
                  AND ((p.Principal_Type = 'USER' AND p.User_ID = @UserId) OR (t.AssigneePrincipalId IS NULL AND t.AssigneeId = @UserId))
            ) OR {ProductPermissionPredicate("Can_Edit_Other_Tasks")} THEN 1 ELSE 0 END AS bit)";

    private static readonly string DeleteSql = ProductPermissionSql("Can_Delete_Tasks");
    private static readonly string SprintSql = ProductPermissionSql("Can_Manage_Sprints");
    private static readonly string EditAnySql = ProductPermissionSql("Can_Edit_Other_Tasks");

    /// <summary>
    /// Product owner and manager hold every product permission implicitly (same model as product user management
    /// and <see cref="EditSql"/>); explicit grants in <paramref name="permissionColumn"/> cover other members.
    /// </summary>
    private static string ProductPermissionSql(string permissionColumn)
        => $"SELECT CAST(CASE WHEN {ProductPermissionPredicate(permissionColumn)} THEN 1 ELSE 0 END AS bit)";

    private static string ProductPermissionPredicate(string permissionColumn) => $@"EXISTS (
                SELECT 1
                FROM dbo.Products pr
                WHERE pr.ID = @ProductId
                  AND (pr.Owner_User_ID = @UserId OR pr.Manager_User_ID = @UserId)
            ) OR EXISTS (
                SELECT 1
                FROM dbo.Product_User_Permissions pup
                INNER JOIN dbo.Product_Users pu
                    ON pu.Product_ID = pup.Product_ID AND pu.User_ID = pup.User_ID
                WHERE pup.Product_ID = @ProductId
                  AND pup.User_ID = @UserId
                  AND pup.{permissionColumn} = 1
                  AND (pu.IS_DELETED IS NULL OR pu.IS_DELETED = 0)
            )";

    public static Task<bool> CanReadAsync(DbConnection connection, int productId, int userId, CancellationToken ct = default, DbTransaction? tx = null)
        => TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, ct, tx);

    public static async Task<bool> CanEditAsync(DbConnection connection, int taskId, int productId, int userId, CancellationToken ct = default, DbTransaction? tx = null)
        => await CanReadAsync(connection, productId, userId, ct, tx)
            && await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Tasks WHERE Id=@TaskId AND ProductId=@ProductId AND IsDeleted=0) THEN 1 ELSE 0 END AS bit)",
                new { TaskId = taskId, ProductId = productId }, tx, cancellationToken: ct))
            && await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                EditSql, new { TaskId = taskId, ProductId = productId, UserId = userId }, tx, cancellationToken: ct));

    /// <summary>Whether the user may edit every task of the product, not only their own.</summary>
    public static Task<bool> CanEditAnyAsync(DbConnection connection, int productId, int userId, CancellationToken ct = default, DbTransaction? tx = null)
        => HasProductPermissionAsync(connection, EditAnySql, productId, userId, ct, tx);

    public static Task<bool> CanDeleteAsync(DbConnection connection, int productId, int userId, CancellationToken ct = default, DbTransaction? tx = null)
        => HasProductPermissionAsync(connection, DeleteSql, productId, userId, ct, tx);

    public static Task<bool> CanManageSprintsAsync(DbConnection connection, int productId, int userId, CancellationToken ct = default, DbTransaction? tx = null)
        => HasProductPermissionAsync(connection, SprintSql, productId, userId, ct, tx);

    private static async Task<bool> HasProductPermissionAsync(DbConnection connection, string permissionSql, int productId, int userId, CancellationToken ct, DbTransaction? tx)
        => await CanReadAsync(connection, productId, userId, ct, tx)
            && await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                permissionSql, new { ProductId = productId, UserId = userId }, tx, cancellationToken: ct));
}
