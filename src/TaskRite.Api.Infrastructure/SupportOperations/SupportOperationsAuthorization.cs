using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportTickets;

namespace TaskRite.Api.Infrastructure.SupportOperations;

/// <summary>SQL predicates that decide who may see a ticket. They are evaluated on every read, including saved notifications.</summary>
public static class SupportOperationsAuthorization
{
    /// <summary>@UserId is an active member of product @ProductId and of its active account.</summary>
    public static readonly string Member = """
        EXISTS(SELECT 1 FROM dbo.Products p JOIN dbo.Users mu ON mu.ID=@UserId JOIN dbo.Accounts ma ON ma.Id=p.AccountId AND ma.Status='active'
         WHERE p.ID=@ProductId AND p.AccountId>0 AND mu.Is_Delete=0 AND mu.Is_Active=1
          AND
        """ + " " + InstallationAccount.MemberPredicate("p.AccountId") + " AND " + ProductMembershipAccess.EligibleMemberPredicate + ")";

    /// <summary>@UserId is a member who owns, manages or may manage the members of product @ProductId.</summary>
    public static readonly string Manager = Member + """
         AND EXISTS(SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND
           (p.Owner_User_ID=@UserId OR p.Manager_User_ID=@UserId OR EXISTS(
              SELECT 1 FROM dbo.Product_Users pu JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId
              WHERE pu.Product_ID=p.ID AND pu.User_ID=@UserId AND ISNULL(pu.IS_DELETED,0)=0
               AND ISNULL(pu.Status,1)=1 AND pr.IsActive=1 AND pr.CanManageMembers=1)))
        """;

    /// <summary>@UserId may see ticket st: its author, its assignee or a member of its sending or target department.</summary>
    public static readonly string Ticket = """
        ISNULL(st.Is_Deleted,0)=0 AND st.EmailMailboxId IS NULL AND
        """ + " " + Member.Replace("@ProductId", "st.Product_ID") + """
         AND (st.Created_By=@UserId OR st.Assigned_To=@UserId OR EXISTS(
              SELECT 1 FROM dbo.Department_Users du JOIN dbo.Departments d ON d.ID=du.Department_ID
              WHERE du.User_ID=@UserId AND du.Is_Deleted=0 AND d.Product_ID=st.Product_ID AND d.Is_Deleted=0
               AND d.ID IN(st.From_Department,st.To_Department)))
        """;

    public static readonly string Notification = "((Messages.SupportTicketId IS NULL AND ISNULL(Messages.Icon,'') NOT IN ('ticket-reply','support-ticket')) OR EXISTS(SELECT 1 FROM dbo.Support_Tickets st WHERE st.ID=Messages.SupportTicketId AND " + Ticket + "))";

    /// <summary>Within a transaction the answer stays true until the transaction ends.</summary>
    public static async Task<bool> CanRead(DbConnection connection, DbTransaction? transaction, int productId, int ticketId, int userId, CancellationToken cancellationToken)
    {
        if (transaction != null && connection.Dialect().Provider == DatabaseProvider.PostgreSql)
        {
            await SupportTicketAccessLocks.HoldAsync(transaction, productId, userId, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                "SELECT 1 FROM dbo.Support_Tickets WHERE ID=@ticketId AND Product_ID=@productId FOR SHARE",
                new { productId, ticketId }, transaction, commandTimeout: 10, cancellationToken: cancellationToken));
        }
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Support_Tickets st WHERE st.ID=@ticketId AND st.Product_ID=@productId AND " + Ticket + ") THEN 1 ELSE 0 END AS bit)",
            new { productId, ticketId, UserId = userId }, transaction, commandTimeout: 10, cancellationToken: cancellationToken));
    }
}
