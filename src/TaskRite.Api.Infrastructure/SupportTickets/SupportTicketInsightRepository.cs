using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>
/// Requester history and ticket followers. Every query applies the interactive ticket read rule
/// (<see cref="InteractiveTicketAuthorization.VisiblePredicate"/>) for the user it returns data to,
/// so neither feature can reveal a ticket or a person the reader could not already see.
/// </summary>
public sealed class SupportTicketInsightRepository : ISupportTicketInsightRepository
{
    internal const int MaxFollowers = 100;

    // Follower-scoped variant of the read rule: "can this follower still read the ticket?"
    public static readonly string FollowerVisible = InteractiveTicketAuthorization.VisiblePredicate.Replace("@UserId", "f.User_ID", StringComparison.Ordinal);

    /// <summary>The author of a ticket the viewer can read.</summary>
    public const string RequesterSql = "SELECT st.Created_By FROM dbo.Support_Tickets_Interactive st WHERE st.ID = @TicketId AND st.Product_ID = @ProductId AND "
        + InteractiveTicketAuthorization.VisiblePredicate;

    public const string RequesterHistorySql = @"
SELECT st.ID AS Id, st.Title, st.Status, st.Priority, st.Created_At AS CreatedAt
FROM dbo.Support_Tickets_Interactive st
WHERE st.Product_ID = @ProductId AND st.Created_By = @RequesterId AND st.ID <> @TicketId AND " + InteractiveTicketAuthorization.VisiblePredicate + @"
ORDER BY st.Created_At DESC, st.ID DESC OFFSET 0 ROWS FETCH NEXT @Limit ROWS ONLY;
SELECT CAST(COUNT(*) AS int) AS TotalCount,
       CAST(SUM(CASE WHEN st.Status IN ('resolved', 'completed', 'closed') THEN 0 ELSE 1 END) AS int) AS OpenCount
FROM dbo.Support_Tickets_Interactive st
WHERE st.Product_ID = @ProductId AND st.Created_By = @RequesterId AND st.ID <> @TicketId AND " + InteractiveTicketAuthorization.VisiblePredicate + ";";

    public static readonly string FollowersSql = @"
SELECT f.User_ID AS UserId,
       COALESCE(" + SupportTicketUserNameSql.AnyName("up") + @", u.Username, 'Unknown') AS Name
FROM dbo.Support_Ticket_Followers f
JOIN dbo.Users u ON u.ID = f.User_ID
LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
WHERE f.Ticket_ID = @TicketId AND f.Product_ID = @ProductId
  AND EXISTS (SELECT 1 FROM dbo.Support_Tickets_Interactive st WHERE st.ID = f.Ticket_ID AND st.Product_ID = f.Product_ID AND " + FollowerVisible + @")
ORDER BY f.Created_At, f.User_ID OFFSET 0 ROWS FETCH NEXT @Max ROWS ONLY";

    private readonly TaskRiteDatabase _database;

    public SupportTicketInsightRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> CanReadTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    public async Task<RequesterHistory?> GetRequesterHistoryAsync(int productId, int ticketId, int viewerId, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var requesterId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            RequesterSql, new { ProductId = productId, TicketId = ticketId, UserId = viewerId }, cancellationToken: cancellationToken));
        if (requesterId is not int requester)
            return null;
        using var grid = await connection.QueryMultipleAsync(new CommandDefinition(
            RequesterHistorySql,
            new { ProductId = productId, TicketId = ticketId, UserId = viewerId, RequesterId = requester, Limit = Math.Clamp(limit, 1, 20) }, cancellationToken: cancellationToken));
        var recent = (await grid.ReadAsync<RequesterTicketSummary>()).ToList();
        var counts = await grid.ReadSingleAsync<(int TotalCount, int? OpenCount)>();
        return new RequesterHistory { RequesterId = requester, Recent = recent, TotalCount = counts.TotalCount, OpenCount = counts.OpenCount ?? 0 };
    }

    public async Task<IReadOnlyList<TicketFollower>?> GetFollowersAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = _database.CreateConnection();
            var followers = await connection.QueryAsync<TicketFollower>(new CommandDefinition(
                FollowersSql,
                new { ProductId = productId, TicketId = ticketId, Max = MaxFollowers },
                cancellationToken: cancellationToken));
            return followers.ToList();
        }
        catch (DbException ex) when (ex.IsMissingObject())
        {
            return null;
        }
    }

    public async Task<bool> SetFollowingAsync(int productId, int ticketId, int userId, bool following, CancellationToken cancellationToken = default)
    {
        var follow = $@"
INSERT INTO dbo.Support_Ticket_Followers (Ticket_ID, User_ID, Product_ID)
SELECT @TicketId, @UserId, @ProductId
WHERE NOT EXISTS (SELECT 1 FROM dbo.Support_Ticket_Followers{_database.Dialect.Hint("UPDLOCK,HOLDLOCK")}WHERE Ticket_ID = @TicketId AND User_ID = @UserId)";
        const string unfollow = "DELETE FROM dbo.Support_Ticket_Followers WHERE Ticket_ID = @TicketId AND User_ID = @UserId AND Product_ID = @ProductId;";
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.ExecuteAsync(new CommandDefinition(
                following ? follow : unfollow,
                new { ProductId = productId, TicketId = ticketId, UserId = userId },
                cancellationToken: cancellationToken));
            return true;
        }
        catch (DbException ex) when (following && ex.IsUniqueViolation())
        {
            // A parallel request of the same user was faster.
            return true;
        }
        catch (DbException ex) when (ex.IsMissingObject())
        {
            return false;
        }
    }
}
