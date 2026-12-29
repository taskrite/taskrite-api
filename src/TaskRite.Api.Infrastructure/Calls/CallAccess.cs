using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calls;

public interface ICallAccess
{
    Task<CallConversation> ReadAsync(int groupId, int productId, int accountId, int userId, CancellationToken ct);
    Task ValidateWorkspaceAsync(int productId, int accountId, int userId, CancellationToken ct);
}

public sealed class CallAccess(IConfiguration config, IWorkItemAccessService workItems) : ICallAccess
{
    private static readonly string MemberSql = @"
            SELECT COUNT(*) FROM dbo.Products p
            JOIN dbo.Users u ON u.ID=@UserId AND u.Is_Active=1 AND u.Is_Delete=0
            WHERE p.ID=@productId AND p.AccountId=@accountId AND p.Deleted_At IS NULL AND " + InstallationAccount.MemberPredicate("p.AccountId") + @" AND
            (p.Owner_User_ID=@UserId OR p.Manager_User_ID=@UserId OR EXISTS
             (SELECT 1 FROM dbo.Product_Users pu WHERE pu.Product_ID=p.ID AND pu.User_ID=@UserId
              AND (pu.IS_DELETED=0 OR pu.IS_DELETED IS NULL)))";

    public async Task ValidateWorkspaceAsync(int productId, int accountId, int userId, CancellationToken ct)
    {
        await using var db = TaskRiteDatabase.From(config).CreateConnection();
        var valid = await db.ExecuteScalarAsync<int>(new CommandDefinition(MemberSql,
            new { productId, accountId, UserId = userId }, cancellationToken: ct));
        if (valid != 1)
            throw new HubException("Call access denied.");
    }

    public async Task<CallConversation> ReadAsync(int groupId, int productId, int accountId, int userId, CancellationToken ct)
    {
        await ValidateWorkspaceAsync(productId, accountId, userId, ct);
        if (!await workItems.CanAccessChatGroupAsync(groupId, userId, ct))
            throw new HubException("Call access denied.");
        await using var db = TaskRiteDatabase.From(config).CreateConnection();
        var isGroup = await db.QuerySingleAsync<bool>(new CommandDefinition(@"
            SELECT IsGroup FROM dbo.ChatGroups WHERE Id=@groupId AND ProductId=@productId AND IsActive=1",
            new { groupId, productId }, cancellationToken: ct));
        var members = (await db.QueryAsync<CallMember>(new CommandDefinition(@"
            SELECT m.UserId, COALESCE(NULLIF(CONCAT(u.Name, ' ', u.Surname), ' '), u.Username) AS Name,
                   up.AvatarUrl
            FROM dbo.ChatGroups g JOIN dbo.ChatGroupMembers m ON m.GroupId=g.Id
            JOIN dbo.Users u ON u.ID=m.UserId AND u.Is_Active=1 AND u.Is_Delete=0
            LEFT JOIN dbo.User_Profiles up ON up.User_ID=u.ID
            WHERE g.Id=@groupId AND g.ProductId=@productId AND g.IsActive=1",
            new { groupId, productId }, cancellationToken: ct))).ToArray();
        if ((!isGroup && members.Length != 2) || members.Length == 0 ||
            members.Select(m => m.UserId).Distinct().Count() != members.Length || !members.Any(m => m.UserId == userId))
            throw new HubException("Call access denied.");
        // Group members validate their own workspace access when joining/heartbeating.
        foreach (var member in isGroup ? members.Where(m => m.UserId == userId) : members)
            await ValidateWorkspaceAsync(productId, accountId, member.UserId, ct);
        return new(groupId, productId, accountId, members, isGroup);
    }
}
