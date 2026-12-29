using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.ProductUserManagement.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
namespace TaskRite.Api.Infrastructure.ProductUserManagement;

public sealed partial class ProductUserManagementRepository
{
    private sealed class ActorScope
    {
        public string Role { get; set; } = "";
        public bool CanManageMembers { get; set; }
        public bool CanDeleteTasks { get; set; }
        public bool CanManageSprints { get; set; }
        public bool CanEditOtherTasks { get; set; }
        public bool CanAccessBilling { get; set; }
        public bool CanAccessDeliveryControl { get; set; }
        public bool CanAssignSupportTickets { get; set; }
    }

    private static async Task<ActorScope?> ReadActorAsync(DbConnection connection, DbTransaction transaction, int productId, int actorUserId, CancellationToken cancellationToken)
    {
        if (!await ProductMembershipMutationLock.TryAcquireAsync(transaction, productId, cancellationToken))
            return null;
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId, actorUserId, cancellationToken: cancellationToken))
            return null;
        return await connection.QuerySingleOrDefaultAsync<ActorScope>(new CommandDefinition($@"
            SELECT pr.Name Role,pr.CanManageMembers,pr.CanAccessBilling,
              CAST(CASE WHEN p.Owner_User_ID=@actorUserId OR p.Manager_User_ID=@actorUserId OR ISNULL(perms.Can_Delete_Tasks,0)=1 THEN 1 ELSE 0 END AS bit) CanDeleteTasks,
              CAST(CASE WHEN p.Owner_User_ID=@actorUserId OR p.Manager_User_ID=@actorUserId OR ISNULL(perms.Can_Manage_Sprints,0)=1 THEN 1 ELSE 0 END AS bit) CanManageSprints,
              CAST(CASE WHEN p.Owner_User_ID=@actorUserId OR p.Manager_User_ID=@actorUserId OR ISNULL(perms.Can_Edit_Other_Tasks,0)=1 THEN 1 ELSE 0 END AS bit) CanEditOtherTasks,
              CAST(CASE WHEN pr.CanAccessDeliveryControl=1 OR ISNULL(perms.Can_Access_Delivery_Control,0)=1 THEN 1 ELSE 0 END AS bit) CanAccessDeliveryControl,
              CAST(CASE WHEN p.Owner_User_ID=@actorUserId OR p.Manager_User_ID=@actorUserId OR ISNULL(perms.Can_Assign_Support_Tickets,0)=1 THEN 1 ELSE 0 END AS bit) CanAssignSupportTickets
            FROM dbo.Product_Users pu JOIN dbo.Products p ON p.ID=pu.Product_ID
            JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId AND pr.IsActive=1
            LEFT JOIN dbo.Product_User_Permissions perms ON perms.Product_ID=pu.Product_ID AND perms.User_ID=pu.User_ID
            WHERE pu.Product_ID=@productId AND pu.User_ID=@actorUserId AND ISNULL(pu.IS_DELETED,0)=0 AND ISNULL(pu.Status,1)=1{connection.Dialect().ForShare("pr")}",
            new { productId, actorUserId }, transaction, cancellationToken: cancellationToken));
    }

    private static Task<string?> LockTargetRoleAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, CancellationToken cancellationToken)
        => connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition($@"
            SELECT pr.Name FROM dbo.Product_Users pu{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
            JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId AND pr.IsActive=1
            JOIN dbo.Users u ON u.ID=pu.User_ID AND u.Is_Active=1 AND u.Is_Delete=0
            WHERE pu.Product_ID=@productId AND pu.User_ID=@userId AND ISNULL(pu.IS_DELETED,0)=0 AND ISNULL(pu.Status,1)=1{connection.Dialect().ForUpdate("pu")}{connection.Dialect().ForShare("pr,u")}",
            new { productId, userId }, transaction, cancellationToken: cancellationToken));

    public async Task<bool> UpdateProductUserRoleAsync(int productId, int userId, string roleName, int actorUserId, string? expectedRoleName, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        var actor = await ReadActorAsync(connection, transaction, productId, actorUserId, cancellationToken);
        var current = await LockTargetRoleAsync(connection, transaction, productId, userId, cancellationToken);
        if (actor?.CanManageMembers != true || current == null || current != expectedRoleName ||
            !ProductRoleAssignmentPolicy.CanAssign(actorUserId, userId, actor.Role, current, roleName))
            return false;
        var roleId = ProductRoles.GetIdOrDefault(roleName);
        // The destination role must still be active at commit; no stale client role catalog.
        var changed = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Product_Users SET RoleId=@roleId,Updated_Date={TurkeySqlTime.Now}
            WHERE Product_ID=@productId AND User_ID=@userId
              AND EXISTS(SELECT 1 FROM dbo.ProductRoles pr WHERE pr.Id=@roleId AND pr.IsActive=1
                AND (pr.CanManageMembers=0 OR @CanManageMembers=1)
                AND (pr.CanAccessDeliveryControl=0 OR @CanAccessDeliveryControl=1)
                AND (pr.CanAccessBilling=0 OR @CanAccessBilling=1){connection.Dialect().ForShare()})",
            new { roleId, productId, userId, actor.CanManageMembers, actor.CanAccessDeliveryControl, actor.CanAccessBilling }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return changed == 1;
    }

    public async Task<bool> UpsertProductUserPermissionsAsync(UpdateProductUserPermissionsRequest request, int actorUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        var actor = await ReadActorAsync(connection, transaction, request.ProductId, actorUserId, cancellationToken);
        var current = await LockTargetRoleAsync(connection, transaction, request.ProductId, request.UserId, cancellationToken);
        if (actor?.CanManageMembers != true || current == null ||
            !ProductRoleAssignmentPolicy.CanAssign(actorUserId, request.UserId, actor.Role, current, current) ||
            RequestsMoreThanActorHas(request, actor))
            return false;
        // The membership gate of ReadActorAsync orders all writers, so the row cannot appear in between.
        var values = new { request.ProductId, request.UserId, request.CanDeleteTasks, request.CanManageSprints, request.CanEditOtherTasks, request.CanAccessDeliveryControl, request.CanAssignSupportTickets, actorUserId };
        var updated = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Product_User_Permissions SET Can_Delete_Tasks=@CanDeleteTasks,Can_Manage_Sprints=@CanManageSprints,
              Can_Edit_Other_Tasks=@CanEditOtherTasks,Can_Access_Delivery_Control=@CanAccessDeliveryControl,
              Can_Assign_Support_Tickets=@CanAssignSupportTickets,Updated_By=@actorUserId,Updated_At=SYSUTCDATETIME()
              WHERE Product_ID=@ProductId AND User_ID=@UserId",
            values, transaction, cancellationToken: cancellationToken));
        if (updated == 0)
        {
            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO dbo.Product_User_Permissions
                  (Product_ID,User_ID,Can_Delete_Tasks,Can_Manage_Sprints,Can_Edit_Other_Tasks,Can_Access_Delivery_Control,Can_Assign_Support_Tickets,Created_By,Created_At)
                VALUES(@ProductId,@UserId,@CanDeleteTasks,@CanManageSprints,@CanEditOtherTasks,@CanAccessDeliveryControl,@CanAssignSupportTickets,@actorUserId,SYSUTCDATETIME())",
                values, transaction, cancellationToken: cancellationToken));
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static bool RequestsMoreThanActorHas(UpdateProductUserPermissionsRequest request, ActorScope actor)
        => (request.CanDeleteTasks && !actor.CanDeleteTasks)
            || (request.CanManageSprints && !actor.CanManageSprints)
            || (request.CanEditOtherTasks && !actor.CanEditOtherTasks)
            || (request.CanAccessDeliveryControl && !actor.CanAccessDeliveryControl)
            || (request.CanAssignSupportTickets && !actor.CanAssignSupportTickets);
}
