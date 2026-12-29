using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketChatRepository : ISupportTicketChatRepository
{
    private readonly TaskRiteDatabase _database;

    public SupportTicketChatRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyCollection<int>> GetUserDepartmentsAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var departments = await connection.QueryAsync<int>(new CommandDefinition(@"
            SELECT d.ID
            FROM Department_Users du
            INNER JOIN Departments d ON d.ID = du.Department_ID
            WHERE du.User_ID = @UserId
              AND du.Is_Deleted = 0
              AND d.Product_ID = @ProductId
              AND d.Is_Deleted = 0",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));

        return departments.ToList();
    }

    public async Task<IReadOnlyCollection<SupportTicketChatItem>> SearchAccessibleTicketsAsync(int productId, int userId, IReadOnlyCollection<int> departmentIds, string? search, CancellationToken cancellationToken = default)
    {
        if (departmentIds.Count == 0)
            return Array.Empty<SupportTicketChatItem>();

        await using var connection = _database.CreateConnection();
        var dialect = connection.Dialect();
        var rows = await connection.QueryAsync<SupportTicketChatItem>(new CommandDefinition($@"
            SELECT {dialect.Top("5")}
                st.ID AS Id,
                st.Title,
                st.Description,
                st.Status,
                st.Priority,
                st.From_Department AS FromDepartmentId,
                st.To_Department AS ToDepartmentId,
                fd.Name AS FromDepartment,
                td.Name AS ToDepartment,
                ISNULL({SupportTicketUserNameSql.FullName("up_created")}, 'Unknown') AS CreatedBy,
                ISNULL({SupportTicketUserNameSql.FullName("up_assigned")}, 'Unassigned') AS AssignedTo,
                st.Created_At AS CreatedAt,
                st.Updated_At AS UpdatedAt
            FROM dbo.Support_Tickets_Interactive st
            LEFT JOIN Departments fd ON st.From_Department = fd.ID
            LEFT JOIN Departments td ON st.To_Department = td.ID
            LEFT JOIN User_Profiles up_created ON st.Created_By = up_created.User_ID
            LEFT JOIN User_Profiles up_assigned ON st.Assigned_To = up_assigned.User_ID
            WHERE st.Product_ID = @ProductId
              AND st.Is_Deleted = 0
              AND (st.From_Department IN @DepartmentIds OR st.To_Department IN @DepartmentIds)
              AND (
                    @Search IS NULL
                    OR st.Title LIKE @Search ESCAPE '~'
                    OR st.Description LIKE @Search ESCAPE '~'
                    OR st.Status LIKE @Search ESCAPE '~'
                    OR fd.Name LIKE @Search ESCAPE '~'
                    OR td.Name LIKE @Search ESCAPE '~'
              )
            ORDER BY st.Created_At DESC{dialect.Limit("5")}",
            new
            {
                ProductId = productId,
                DepartmentIds = departmentIds,
                Search = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Replace("~", "~~")}%"
            },
            cancellationToken: cancellationToken));

        return rows.ToList();
    }

    public async Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    public async Task<bool> CanAccessChatGroupAsync(int productId, int groupId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.ChatGroupMembers member
            INNER JOIN dbo.ChatGroups chat ON chat.Id = member.GroupId
            WHERE member.GroupId = @GroupId AND member.UserId = @UserId
              AND chat.ProductId = @ProductId AND chat.IsActive = 1",
            new { ProductId = productId, GroupId = groupId, UserId = userId },
            cancellationToken: cancellationToken));

        return count > 0;
    }

    public async Task<SupportTicketChatItem?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<SupportTicketChatItem>(new CommandDefinition($@"
            SELECT
                st.ID AS Id,
                st.Title,
                st.Description,
                st.Status,
                st.Priority,
                st.From_Department AS FromDepartmentId,
                st.To_Department AS ToDepartmentId,
                fd.Name AS FromDepartment,
                td.Name AS ToDepartment,
                ISNULL({SupportTicketUserNameSql.FullName("up_created")}, 'Unknown') AS CreatedBy,
                ISNULL({SupportTicketUserNameSql.FullName("up_assigned")}, 'Unassigned') AS AssignedTo,
                st.Created_At AS CreatedAt,
                st.Updated_At AS UpdatedAt
            FROM dbo.Support_Tickets_Interactive st
            LEFT JOIN Departments fd ON st.From_Department = fd.ID
            LEFT JOIN Departments td ON st.To_Department = td.ID
            LEFT JOIN User_Profiles up_created ON st.Created_By = up_created.User_ID
            LEFT JOIN User_Profiles up_assigned ON st.Assigned_To = up_assigned.User_ID
            WHERE st.ID = @TicketId
              AND st.Product_ID = @ProductId
              AND st.Is_Deleted = 0",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));
    }

    public async Task AddSupportTicketMessageAsync(int groupId, int userId, SupportTicketChatItem ticket, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(ChatShareMessages.InsertSql(connection.Dialect()),
            new { GroupId = groupId, UserId = userId, Message = TaskShareContent.TicketReference(ticket.Id), SentAt = TurkeyTime.Now },
            cancellationToken: cancellationToken));
    }
}


