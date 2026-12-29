namespace TaskRite.Api.Infrastructure.Departments;

internal static class DepartmentMembershipSql
{
    /// <summary>
    /// Requires <c>dbo.Department_Users du</c>. A department place counts only while its user belongs to the product:
    /// databases from before member removal cleaned up still hold places of removed members.
    /// </summary>
    public const string CurrentMemberPredicate = @"du.Is_Deleted = 0 AND EXISTS (
                        SELECT 1
                        FROM dbo.Departments own
                        INNER JOIN dbo.Products p ON p.ID = own.Product_ID
                        WHERE own.ID = du.Department_ID
                          AND (p.Owner_User_ID = du.User_ID OR p.Manager_User_ID = du.User_ID OR EXISTS (
                            SELECT 1 FROM dbo.Product_Users pu
                            WHERE pu.Product_ID = p.ID AND pu.User_ID = du.User_ID AND ISNULL(pu.IS_DELETED, 0) = 0)))";
}
