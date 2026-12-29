using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketHistoryRepository : ISupportTicketHistoryRepository
{
    private readonly TaskRiteDatabase _database;

    public SupportTicketHistoryRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<TicketHistoryItemDto>> GetHistoryAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var history = await connection.QueryAsync<TicketHistoryItemDto>(new CommandDefinition($@"
            SELECT
                h.ID AS id,
                h.Action_Type AS actionType,
                h.Field_Changed AS fieldChanged,
                h.Old_Value AS oldValue,
                h.New_Value AS newValue,
                COALESCE(h.Actor_User_ID, 0) AS actorUserId,
                COALESCE({SupportTicketUserNameSql.AnyName("up")}, 'System') AS actorName,
                h.Actor_Department AS actorDepartment,
                h.Notes AS notes,
                h.Created_At AS createdAt
            FROM Support_Ticket_History h
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = h.Actor_User_ID
            INNER JOIN dbo.Support_Tickets_Interactive st ON h.Ticket_ID = st.ID
            WHERE h.Ticket_ID = @TicketId
              AND st.Product_ID = @ProductId
              AND st.Is_Deleted = 0
              AND CHARINDEX('[[INTERNAL_NOTE]]',CONCAT(h.Old_Value,h.New_Value,h.Notes) COLLATE Latin1_General_100_CI_AS)=0
              AND NOT EXISTS (SELECT 1 FROM dbo.Support_Ticket_Responses privateResponse
                  WHERE privateResponse.Ticket_ID=h.Ticket_ID
                    AND CAST(privateResponse.ID AS varchar(32))=h.New_Value
                    AND h.Action_Type='response_added'
                    AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(privateResponse.Content,'') COLLATE Latin1_General_100_CI_AS)>0)
            ORDER BY h.Created_At ASC, h.ID ASC",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));

        return history.ToList();
    }
}


