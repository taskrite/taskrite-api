using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Billing;

internal static class StorageUsageSql
{
    /// <summary>
    /// Requires <c>dbo.CDN_Files f</c> and <c>dbo.Products p</c>. Deleting a file or its whole product does not free
    /// the disk at once, so both keep counting for 30 days.
    /// </summary>
    public static string CountedFilePredicate(SqlDialect d)
    {
        var retentionStart = d.DateAdd("day", "-30", "SYSUTCDATETIME()");
        return $"(p.Deleted_At IS NULL OR p.Deleted_At >= {retentionStart}) AND (f.Is_Deleted = 0 OR (f.Is_Deleted = 1 AND f.Deleted_At >= {retentionStart}))";
    }
}
