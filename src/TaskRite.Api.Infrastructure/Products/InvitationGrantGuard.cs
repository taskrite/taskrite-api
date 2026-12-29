using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

/// <summary>
/// Checks, inside the caller's transaction, that the sender may still give the invited role.
/// It runs when the invitation is sent and again when it is accepted, because roles can change in between.
/// </summary>
internal static class InvitationGrantGuard
{
    public static async Task RequireAsync(DbConnection connection, DbTransaction transaction, int productId, int actorId, int? targetId, string? role, CancellationToken cancellationToken)
    {
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId, actorId, cancellationToken: cancellationToken))
            throw new UnauthorizedAccessException("Invitation permission revoked.");

        // The roles and memberships read here must stay as they are until the invitation is written.
        var d = connection.Dialect();
        var actorRole = await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition($@"
            SELECT pr.Name FROM dbo.Product_Users pu JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId
            WHERE pu.Product_ID=@productId AND pu.User_ID=@actorId AND ISNULL(pu.IS_DELETED,0)=0
              AND ISNULL(pu.Status,1)=1 AND pr.IsActive=1 AND pr.CanManageMembers=1{d.ForShare()}",
            new { productId, actorId }, transaction, cancellationToken: cancellationToken));

        var roleId = ProductRoles.GetIdOrDefault(role);
        var activeRole = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT Id FROM dbo.ProductRoles WHERE Id=@roleId AND IsActive=1{d.ForShare()}",
            new { roleId }, transaction, cancellationToken: cancellationToken));
        var exceedsActor = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(*) FROM dbo.ProductRoles requested
            JOIN dbo.Product_Users pu ON pu.Product_ID=@productId AND pu.User_ID=@actorId
            JOIN dbo.ProductRoles owned ON owned.Id=pu.RoleId
            WHERE requested.Id=@roleId AND requested.IsActive=1 AND
              ((requested.CanManageMembers=1 AND owned.CanManageMembers=0) OR
               (requested.CanAccessDeliveryControl=1 AND owned.CanAccessDeliveryControl=0) OR
               (requested.CanAccessBilling=1 AND owned.CanAccessBilling=0))",
            new { productId, actorId, roleId }, transaction, cancellationToken: cancellationToken));
        if (exceedsActor != 0 || activeRole == null)
            throw new UnauthorizedAccessException("Invitation role capability denied.");

        var targetRole = targetId.HasValue
            ? await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition($@"
            SELECT pr.Name FROM dbo.Product_Users pu JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId
            WHERE pu.Product_ID=@productId AND pu.User_ID=@targetId AND ISNULL(pu.IS_DELETED,0)=0{d.ForShare()}",
                new { productId, targetId }, transaction, cancellationToken: cancellationToken))
            : null;
        // Unknown/new invitation subjects have no higher existing role; they still cannot receive more than the inviter owns.
        if (actorRole == null || !ProductRoleAssignmentPolicy.CanInvite(actorId, targetId, actorRole, targetRole, role))
            throw new UnauthorizedAccessException("Invitation role assignment denied.");
    }
}
