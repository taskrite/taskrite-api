namespace TaskRite.Api.Infrastructure.Authorization;

/// <summary>Queries that take @ProductId and @UserId and return one bit: may this user act on content of others?</summary>
internal static class MemberPermissionSql
{
    /// <summary>Delete task comments and files of other members.</summary>
    public static readonly string DeleteTaskContent = MemberWith("Can_Delete_Tasks");

    /// <summary>Delete support ticket replies and files of other members.</summary>
    public static readonly string ManageSupportTickets = MemberWith("Can_Assign_Support_Tickets");

    /// <summary>An active product member with the given permission column, or the product's owner or manager.</summary>
    private static string MemberWith(string permissionColumn) => $@"
                SELECT CAST(CASE WHEN EXISTS (
                    SELECT 1
                    FROM dbo.Product_User_Permissions pup
                    INNER JOIN dbo.Product_Users pu
                        ON pu.Product_ID = pup.Product_ID AND pu.User_ID = pup.User_ID
                    INNER JOIN dbo.Products p ON p.ID = pup.Product_ID AND p.Deleted_At IS NULL
                    WHERE pup.Product_ID = @ProductId
                      AND pup.User_ID = @UserId
                      AND pup.{permissionColumn} = 1
                      AND (pu.IS_DELETED IS NULL OR pu.IS_DELETED = 0)
                ) OR EXISTS (
                    SELECT 1
                    FROM dbo.Products pr
                    WHERE pr.ID = @ProductId AND pr.Deleted_At IS NULL
                      AND (pr.Owner_User_ID = @UserId OR pr.Manager_User_ID = @UserId)
                ) THEN 1 ELSE 0 END AS bit)";
}
