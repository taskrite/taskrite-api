using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>Names of the people acting on a ticket, as they are written to the ticket history.</summary>
internal static class SupportTicketActorReader
{
    public static async Task<TicketActorContext> ReadContextAsync(DbConnection connection, int productId, int userId, CancellationToken cancellationToken)
    {
        var dialect = connection.Dialect();
        var actor = await connection.QueryFirstOrDefaultAsync<TicketActorContext>(new CommandDefinition($@"
            SELECT {dialect.Top("1")}
                COALESCE({SupportTicketUserNameSql.AnyName("up")}, u.Username, 'Unknown') AS ActorName,
                d.ID AS DepartmentId,
                d.Name AS DepartmentName
            FROM Users u
            LEFT JOIN User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN Department_Users du ON du.User_ID = u.ID AND du.Is_Deleted = 0
            LEFT JOIN Departments d ON d.ID = du.Department_ID AND d.Product_ID = @ProductId AND d.Is_Deleted = 0
            WHERE u.ID = @UserId
            -- Same choice as SupportTicketUserDepartmentRepository: the primary department, else the earliest membership.
            ORDER BY CASE WHEN d.ID IS NULL THEN 1 ELSE 0 END, ISNULL(du.Is_Primary, 0) DESC,
                CASE WHEN du.Joined_Date IS NULL THEN 0 ELSE 1 END, du.Joined_Date ASC, du.ID ASC{dialect.Limit("1")}",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));

        return actor ?? new TicketActorContext();
    }

    /// <summary>Full name, else the username, else "User {id}".</summary>
    public static async Task<string> ReadDisplayNameAsync(DbConnection connection, DbTransaction? transaction, int userId, CancellationToken cancellationToken)
    {
        var displayName = await connection.QueryFirstOrDefaultAsync<string?>(new CommandDefinition($@"
            SELECT {SupportTicketUserNameSql.AnyName("up")}
            FROM Users u
            LEFT JOIN User_Profiles up ON up.User_ID = u.ID
            WHERE u.ID = @UserId",
            new { UserId = userId },
            transaction,
            cancellationToken: cancellationToken));
        if (!string.IsNullOrWhiteSpace(displayName))
            return displayName.Trim();

        var username = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT Username FROM Users WHERE ID = @UserId",
            new { UserId = userId },
            transaction,
            cancellationToken: cancellationToken));
        return string.IsNullOrWhiteSpace(username) ? $"User {userId}" : username.Trim();
    }
}
