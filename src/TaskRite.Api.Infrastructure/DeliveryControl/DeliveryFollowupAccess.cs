using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

public static class DeliveryFollowupAccess
{
    public static async Task<bool> CanManageAsync(DbConnection connection, DbTransaction tx, int productId, int userId, CancellationToken ct)
        => await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, ct, tx) && await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Product_Users pu
              JOIN dbo.Users actor ON actor.ID=pu.User_ID AND actor.Is_Active=1 AND actor.Is_Delete=0
              LEFT JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId
              LEFT JOIN dbo.Product_User_Permissions p ON p.Product_ID=pu.Product_ID AND p.User_ID=pu.User_ID
              WHERE pu.Product_ID=@productId AND pu.User_ID=@userId AND ISNULL(pu.IS_DELETED,0)=0 AND ISNULL(pu.Status,1)=1
                AND (pu.RoleId IS NULL OR pr.IsActive=1) AND (pr.CanManageMembers=1 OR p.Can_Access_Delivery_Control=1)) THEN 1 ELSE 0 END AS bit)
            """, new { productId, userId }, tx, cancellationToken: ct));

    public static async Task<bool> CanReadWorkAsync(DbConnection connection, DbTransaction tx, int productId, string workType, int workId, int userId, CancellationToken ct)
    {
        if (productId <= 0 || workId <= 0 || userId <= 0)
            return false;
        if (!await IsActiveUserAsync(connection, tx, userId, ct))
            return false;
        return workType switch
        {
            "Task" => await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, ct, tx) && await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Tasks WHERE Id=@workId AND ProductId=@productId AND IsDeleted=0) THEN 1 ELSE 0 END AS bit)",
                new { workId, productId }, tx, cancellationToken: ct)),
            "Ticket" => await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Support_Tickets_Interactive st WHERE st.ID=@workId AND st.Product_ID=@ProductId AND "
                + InteractiveTicketAuthorization.VisiblePredicate + ") THEN 1 ELSE 0 END AS bit)",
                new { workId, ProductId = productId, UserId = userId }, tx, cancellationToken: ct)),
            _ => false
        };
    }

    public static Task<bool> IsActiveUserAsync(DbConnection connection, DbTransaction tx, int userId, CancellationToken ct)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Users WHERE ID=@userId AND Is_Active=1 AND Is_Delete=0) THEN 1 ELSE 0 END AS bit)",
            new { userId }, tx, cancellationToken: ct));

    /// <summary>Where the notification of a follow-up leads: the work item, opened in its drawer.</summary>
    internal static string ActionUrl(int productId, string workType, int workId) => workType == "Task"
        ? $"/crm/dashboard?taskId={workId}&taskDrawer=1"
        : $"/crm/dashboard?ticketId={workId}&ticketDrawer=1&productId={productId}";

    // Work row is locked before follow-up rows, serializing requests with supported reassignment writers.
    public static async Task<int?> OwnerAsync(DbConnection connection, DbTransaction tx, int productId, string workType, int workId, CancellationToken ct)
    {
        var d = connection.Dialect();
        if (workType == "Task")
        {
            if (!await TaskRowLock.TakeAsync(connection, tx, workId, ct))
                return null;
            return await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition("""
                SELECT CASE WHEN p.Principal_Type='AGENT' OR LOWER(COALESCE(pc.Status,'')) IN ('done','completed','production') THEN NULL ELSE COALESCE(p.User_ID,t.AssigneeId) END
                FROM dbo.Tasks t
                LEFT JOIN dbo.Principals p ON p.ID=t.AssigneePrincipalId
                LEFT JOIN dbo.ProductColumns pc ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
                WHERE t.ProductId=@productId AND t.Id=@workId AND t.IsDeleted=0
                """, new { productId, workId }, tx, cancellationToken: ct));
        }
        return await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition($"""
            SELECT Assigned_To FROM dbo.Support_Tickets_Interactive{d.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Product_ID=@productId AND ID=@workId AND Is_Deleted=0 AND Status IN ('open','in-progress','in_progress','reopened'){d.ForUpdate()}
            """, new { productId, workId }, tx, cancellationToken: ct));
    }

    /// <summary>Checked again when the notification is sent: the request must still be open and everyone still allowed.</summary>
    public static async Task<bool> MayNotifyAsync(DbConnection connection, DbTransaction tx, int productId, int followupId, int userId, string? actionUrl, CancellationToken ct)
    {
        var row = await connection.QuerySingleOrDefaultAsync<Envelope>(new CommandDefinition("""
            SELECT WorkType,WorkId,RequestedByUserId FROM dbo.DeliveryFollowups f
            JOIN dbo.Users sender ON sender.ID=f.RequestedByUserId AND sender.Is_Active=1 AND sender.Is_Delete=0
            WHERE f.Id=@followupId AND f.ProductId=@productId AND f.RequestedToUserId=@userId AND f.Status='awaitingResponse'
            """, new { productId, followupId, userId }, tx, cancellationToken: ct));
        return row is not null
            && actionUrl == ActionUrl(productId, row.WorkType, row.WorkId)
            && await CanManageAsync(connection, tx, productId, row.RequestedByUserId, ct)
            && await CanReadWorkAsync(connection, tx, productId, row.WorkType, row.WorkId, row.RequestedByUserId, ct)
            && await CanReadWorkAsync(connection, tx, productId, row.WorkType, row.WorkId, userId, ct)
            && await OwnerAsync(connection, tx, productId, row.WorkType, row.WorkId, ct) == userId;
    }

    private sealed class Envelope
    {
        public string WorkType { get; set; } = "";
        public int WorkId { get; set; }
        public int RequestedByUserId { get; set; }
    }
}
