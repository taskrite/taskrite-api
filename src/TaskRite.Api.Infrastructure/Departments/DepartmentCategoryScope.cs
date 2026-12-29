namespace TaskRite.Api.Infrastructure.Departments;

public static class DepartmentCategoryScope
{
    // NULL alone is not ownership evidence: old user-created categories were global too.
    // Only system-marked records without a user creator are trusted global seeds.
    public const string ReadablePredicate = @"dc.Is_Active = 1 AND (
        (dc.Product_ID = @ProductId AND dc.Is_System = 0)
        OR (dc.Product_ID IS NULL AND dc.Is_System = 1 AND dc.Created_By IS NULL))";
}
