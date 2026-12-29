using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Authorization;

namespace TaskRite.Api.Infrastructure.Cdn;

/// <summary>
/// Who may delete a file that somebody else uploaded. Every query takes @ProductId, @EntityId and @UserId and
/// returns one bit.
/// </summary>
internal static class CdnDeletePermissionSql
{
    /// <summary>An administrator of the active chat group the file was sent to.</summary>
    private const string ChatGroupAdministrator = @"
                SELECT CAST(CASE WHEN EXISTS (
                    SELECT 1
                    FROM dbo.ChatGroupMembers cgm
                    INNER JOIN dbo.ChatGroups cg ON cg.Id = cgm.GroupId
                    WHERE cgm.GroupId = @EntityId
                      AND cgm.UserId = @UserId
                      AND cgm.IsAdmin = 1
                      AND cg.ProductId = @ProductId
                      AND cg.IsActive = 1
                ) THEN 1 ELSE 0 END AS bit)";

    private const string ProductOwnerOrManager = @"
                SELECT CAST(CASE WHEN EXISTS (
                    SELECT 1
                    FROM dbo.Products p
                    WHERE p.ID = @ProductId AND p.Deleted_At IS NULL
                      AND (p.Owner_User_ID = @UserId OR p.Manager_User_ID = @UserId)
                ) THEN 1 ELSE 0 END AS bit)";

    /// <summary>The query for a module; null when only the uploader may delete.</summary>
    public static string? For(string? module) => (module ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        CdnModules.Tasks => MemberPermissionSql.DeleteTaskContent,
        CdnModules.Tickets => MemberPermissionSql.ManageSupportTickets,
        CdnModules.Chat => ChatGroupAdministrator,
        CdnModules.General => ProductOwnerOrManager,
        _ => null
    };
}
