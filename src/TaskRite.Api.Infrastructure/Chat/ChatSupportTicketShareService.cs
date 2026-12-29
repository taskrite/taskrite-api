using System.Data.Common;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatSupportTicketShareService(
    IConfiguration configuration,
    IWorkItemAccessService workItemAccess) : IChatSupportTicketShareService
{
    private const int MaxSearchLength = 100;

    private const string SelectTicket = @"
            SELECT
                st.ID,
                st.Title,
                st.Description,
                st.Status,
                st.Priority,
                ISNULL(fd.Name, '') as FromDepartment,
                ISNULL(td.Name, '') as ToDepartment,
                ISNULL(creator.Username, '') as CreatedBy,
                ISNULL(assignee.Username, '') as AssignedTo,
                st.Created_At,
                st.Updated_At
            FROM dbo.Support_Tickets_Interactive st
            LEFT JOIN dbo.Departments fd ON fd.ID = st.From_Department
            LEFT JOIN dbo.Departments td ON td.ID = st.To_Department
            LEFT JOIN dbo.Users creator ON creator.ID = st.Created_By
            LEFT JOIN dbo.Users assignee ON assignee.ID = st.Assigned_To
            WHERE st.ID = @ticketId";

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<List<SharedTicketDto>>> FindTicketsAsync(ChatCaller caller, int productId, string search)
    {
        var hasSearch = !string.IsNullOrWhiteSpace(search);
        if (hasSearch && search.Length > MaxSearchLength)
            return ChatError.Invalid("Search text can be at most 100 characters.");
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        if (await ChatUserQueries.FindUserIdAsync(connection, caller.Username) is not { } userId)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessSupportTicketProductAsync(productId, userId))
            return ChatError.Forbidden;

        // Without a search text only the latest tickets are offered.
        var top = hasSearch ? "" : _database.Dialect.Top("10");
        var limit = hasSearch ? "" : _database.Dialect.Limit("10");
        var searchCondition = hasSearch
            ? @"
              AND (st.Title LIKE @search ESCAPE '\'
                   OR st.Description LIKE @search ESCAPE '\'
                   OR st.Status LIKE @search ESCAPE '\'
                   OR st.Priority LIKE @search ESCAPE '\'
                   OR fd.Name LIKE @search ESCAPE '\'
                   OR td.Name LIKE @search ESCAPE '\')"
            : "";
        await using var command = connection.CreateCommand();
        command.CommandText = $@"
                    SELECT{top}
                        st.ID,
                        st.Title,
                        st.Description,
                        st.Status,
                        st.Priority,
                        ISNULL(fd.Name, '') as FromDepartment,
                        ISNULL(td.Name, '') as ToDepartment,
                        ISNULL(creator.Username, '') as CreatedBy,
                        ISNULL(assignee.Username, '') as AssignedTo,
                        st.Created_At,
                        st.Updated_At
                    FROM dbo.Support_Tickets_Interactive st
                    LEFT JOIN dbo.Departments fd ON fd.ID = st.From_Department
                    LEFT JOIN dbo.Departments td ON td.ID = st.To_Department
                    LEFT JOIN dbo.Users creator ON creator.ID = st.Created_By
                    LEFT JOIN dbo.Users assignee ON assignee.ID = st.Assigned_To
                    WHERE st.Product_ID = @productId
                      AND (st.Is_Deleted = 0 OR st.Is_Deleted IS NULL)
                      AND EXISTS (
                          SELECT 1
                          FROM dbo.Department_Users du
                          INNER JOIN dbo.Departments d ON d.ID = du.Department_ID
                          WHERE du.User_ID = @userId
                            AND d.Product_ID = @productId
                            AND (du.Is_Deleted = 0 OR du.Is_Deleted IS NULL)
                            AND (d.Is_Deleted = 0 OR d.Is_Deleted IS NULL)
                            AND (
                                du.Department_ID = st.From_Department
                                OR du.Department_ID = st.To_Department
                            )
                      )
                      {searchCondition}
                    ORDER BY st.ID DESC{limit}
                ";
        command.AddParameter("@productId", productId);
        command.AddParameter("@userId", userId);
        if (hasSearch)
            command.AddParameter("@search", ChatUserQueries.ContainsPattern(search));

        var tickets = new List<SharedTicketDto>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tickets.Add(new SharedTicketDto
            {
                id = reader.GetInt32(0),
                title = reader.StringOrNull(1) ?? "",
                description = reader.StringOrNull(2) ?? "",
                status = reader.StringOrNull(3) ?? "open",
                priority = reader.StringOrNull(4) ?? "medium",
                fromDepartment = reader.StringOrNull(5) ?? "",
                toDepartment = reader.StringOrNull(6) ?? "",
                createdBy = reader.GetString(7),
                assignedTo = reader.GetString(8),
                createdAt = reader.IsDBNull(9) ? TurkeyTime.Now : reader.GetDateTime(9),
                updatedAt = reader.IsDBNull(10) ? null : reader.GetDateTime(10)
            });
        }
        return tickets;
    }

    public async Task<ChatResult<TicketSummaryDto>> GetTicketAsync(ChatCaller caller, int ticketId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessSupportTicketAsync(ticketId, caller.UserId))
            return ChatError.Forbidden;
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = SelectTicket + " AND (st.Is_Deleted = 0 OR st.Is_Deleted IS NULL)";
        command.AddParameter("@ticketId", ticketId);
        return await ReadTicketAsync(command) is { } ticket ? ticket : ChatError.NotFound();
    }

    public async Task<ChatResult<TicketDataResponseDto<TicketSummaryDto>>> ShareAsync(ChatCaller caller, SendSupportTicketMessageDto dto)
    {
        if (dto == null || dto.GroupId <= 0 || dto.TicketId <= 0)
            return ChatError.Invalid("Invalid data.");
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        if (await ChatUserQueries.FindUserIdAsync(connection, caller.Username) is not { } userId)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(dto.GroupId, userId))
            return ChatError.Forbidden;
        if (!await workItemAccess.CanAccessSupportTicketAsync(dto.TicketId, userId)
            || !await workItemAccess.CanLinkSupportTicketToChatGroupAsync(dto.TicketId, dto.GroupId, userId))
            return ChatError.Forbidden;
        if (await workItemAccess.GetChatGroupProductIdAsync(dto.GroupId) is not { } productId)
            return ChatError.Forbidden;

        await using var command = connection.CreateCommand();
        command.CommandText = SelectTicket + " AND st.Product_ID = @productId AND (st.Is_Deleted = 0 OR st.Is_Deleted IS NULL)";
        command.AddParameter("@ticketId", dto.TicketId);
        command.AddParameter("@productId", productId);
        var ticket = await ReadTicketAsync(command);
        if (ticket == null)
            return ChatError.NotFound("Support ticket not found");

        await ChatShareMessages.InsertAsync(connection, dto.GroupId, userId, TaskShareContent.TicketReference(dto.TicketId));
        return new TicketDataResponseDto<TicketSummaryDto> { TicketData = ticket };
    }

    private static async Task<TicketSummaryDto?> ReadTicketAsync(DbCommand command)
    {
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;
        return new TicketSummaryDto
        {
            id = reader.GetInt32(0),
            title = reader.StringOrNull(1) ?? "",
            description = reader.StringOrNull(2) ?? "",
            status = reader.StringOrNull(3) ?? "open",
            priority = reader.StringOrNull(4) ?? "medium",
            fromDepartment = reader.StringOrNull(5) ?? "",
            toDepartment = reader.StringOrNull(6) ?? "",
            createdBy = reader.GetString(7),
            assignedTo = reader.GetString(8),
            createdAt = reader.IsDBNull(9) ? TurkeyTime.Now : reader.GetDateTime(9),
            updatedAt = reader.IsDBNull(10) ? null : reader.GetDateTime(10)
        };
    }
}
