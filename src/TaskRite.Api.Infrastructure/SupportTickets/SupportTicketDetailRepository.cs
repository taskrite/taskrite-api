using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketDetailRepository : ISupportTicketDetailRepository
{
    private readonly TaskRiteDatabase _database;

    public SupportTicketDetailRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    public async Task<SupportTicketDetailDto?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<TicketDetailRow>(new CommandDefinition($@"
            SELECT
                st.ID AS Id,
                st.Title,
                st.Description,
                st.Status,
                st.Priority,
                st.From_Department AS FromDepartmentId,
                st.To_Department AS ToDepartmentId,
                fd.Name AS FromDepartmentName,
                td.Name AS ToDepartmentName,
                st.Created_By AS CreatedById,
                st.Assigned_To AS AssignedToId,
                st.Created_At AS CreatedAt,
                st.Updated_At AS UpdatedAt,
                st.Completed_At AS CompletedAt,
                {InteractiveTicketSlaSql.FirstResponseAt} AS FirstOperationalResponseAt,
                {SupportTicketUserNameSql.FullName("up")} AS CreatedByName,
                up.AvatarUrl AS CreatedByAvatarUrl,
                {SupportTicketUserNameSql.FullName("aup")} AS AssignedUserName,
                aup.AvatarUrl AS AssignedUserAvatarUrl
            FROM dbo.Support_Tickets_Interactive st
            LEFT JOIN Departments fd ON st.From_Department = fd.ID
            LEFT JOIN Departments td ON st.To_Department = td.ID
            LEFT JOIN Users u ON st.Created_By = u.ID
            LEFT JOIN User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN Users au ON st.Assigned_To = au.ID
            LEFT JOIN User_Profiles aup ON aup.User_ID = au.ID
            WHERE st.ID = @TicketId
              AND st.Product_ID = @ProductId
              AND st.Is_Deleted = 0",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));

        return row == null ? null : MapTicket(row);
    }

    private static SupportTicketDetailDto MapTicket(TicketDetailRow row)
    {
        return new SupportTicketDetailDto
        {
            id = row.Id,
            title = row.Title,
            description = row.Description,
            status = row.Status,
            priority = row.Priority,
            fromDepartment = row.FromDepartmentId,
            toDepartment = row.ToDepartmentId,
            createdBy = new TicketUserDto
            {
                id = row.CreatedById,
                name = string.IsNullOrWhiteSpace(row.CreatedByName) ? "Unknown" : row.CreatedByName,
                department = row.FromDepartmentName ?? "",
                avatarUrl = row.CreatedByAvatarUrl,
                profileImageUrl = row.CreatedByAvatarUrl
            },
            assignedTo = row.AssignedToId.HasValue
                ? new TicketUserDto
                {
                    id = row.AssignedToId.Value,
                    name = string.IsNullOrWhiteSpace(row.AssignedUserName) ? "Unassigned" : row.AssignedUserName,
                    avatarUrl = row.AssignedUserAvatarUrl,
                    profileImageUrl = row.AssignedUserAvatarUrl
                }
                : null,
            createdAt = row.CreatedAt,
            updatedAt = row.UpdatedAt ?? row.CreatedAt,
            FirstOperationalResponseAt = row.FirstOperationalResponseAt,
            completedAt = row.CompletedAt
        };
    }

    public async Task<IReadOnlyCollection<TicketResponseDto>> GetResponsesAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var dialect = connection.Dialect();
        var rows = await connection.QueryAsync<TicketResponseRow>(new CommandDefinition($@"
            SELECT str.ID AS Id,
                   str.Content,
                   str.Created_By AS CreatedBy,
                   str.Created_At AS CreatedAt,
                   COALESCE({SupportTicketUserNameSql.AnyName("up")}, u.Username) AS AuthorName,
                   up.AvatarUrl AS AuthorAvatarUrl,
                   COALESCE(
                       (SELECT {dialect.Top("1")} NULLIF(LTRIM(RTRIM(h.Actor_Department)), '')
                        FROM Support_Ticket_History h
                        WHERE h.Ticket_ID = str.Ticket_ID
                          AND h.Action_Type = 'response_added'
                          AND h.New_Value = CAST(str.ID AS varchar(32))
                          AND h.Actor_User_ID = str.Created_By
                          AND NULLIF(LTRIM(RTRIM(h.Actor_Department)), '') IS NOT NULL
                        ORDER BY h.Created_At ASC, h.ID ASC{dialect.Limit("1")}),
                       CASE
                           WHEN membership.ContextDepartmentCount = 1 THEN membership.ContextDepartmentName
                           WHEN membership.MembershipCount = 1 THEN membership.SingleDepartmentName
                           ELSE NULL
                       END
                   ) AS AuthorDepartment
            FROM Support_Ticket_Responses str
            INNER JOIN dbo.Support_Tickets_Interactive st ON st.ID = str.Ticket_ID
            LEFT JOIN Users u ON str.Created_By = u.ID
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN (
                SELECT
                    du.User_ID,
                    COUNT(*) AS MembershipCount,
                    MAX(d.Name) AS SingleDepartmentName,
                    SUM(CASE WHEN ticketDepartments.DepartmentId IS NOT NULL THEN 1 ELSE 0 END) AS ContextDepartmentCount,
                    MAX(CASE WHEN ticketDepartments.DepartmentId IS NOT NULL THEN d.Name END) AS ContextDepartmentName
                FROM Department_Users du
                INNER JOIN Departments d ON d.ID = du.Department_ID
                LEFT JOIN (
                    SELECT From_Department AS DepartmentId FROM dbo.Support_Tickets_Interactive WHERE ID = @TicketId
                    UNION ALL
                    SELECT To_Department FROM dbo.Support_Tickets_Interactive WHERE ID = @TicketId
                ) ticketDepartments ON ticketDepartments.DepartmentId = d.ID
                WHERE du.Is_Deleted = 0
                  AND d.Product_ID = @ProductId
                  AND d.Is_Deleted = 0
                GROUP BY du.User_ID
            ) membership ON membership.User_ID = str.Created_By
            WHERE str.Ticket_ID = @TicketId
              AND str.Is_Deleted = 0
              AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(str.Content,'') COLLATE Latin1_General_100_CI_AS)=0
              AND st.Product_ID = @ProductId
              AND st.Is_Deleted = 0
            ORDER BY str.Created_At ASC, str.ID ASC",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));

        return rows.Select(MapResponse).ToList();
    }

    private static TicketResponseDto MapResponse(TicketResponseRow row)
    {
        // Rows without an author were written before replies recorded who sent them.
        if (row.CreatedBy is not int authorId)
        {
            return new TicketResponseDto
            {
                id = row.Id,
                content = row.Content,
                isAutomated = true,
                origin = "legacy",
                author = new TicketUserDto { id = 0, name = "Unknown" },
                createdAt = row.CreatedAt
            };
        }

        return new TicketResponseDto
        {
            id = row.Id,
            content = row.Content,
            isAutomated = false,
            origin = "human",
            author = new TicketUserDto
            {
                id = authorId,
                name = string.IsNullOrWhiteSpace(row.AuthorName) ? "Unknown" : row.AuthorName,
                department = row.AuthorDepartment ?? "",
                avatarUrl = row.AuthorAvatarUrl,
                profileImageUrl = row.AuthorAvatarUrl
            },
            createdAt = row.CreatedAt
        };
    }

    public async Task<IReadOnlyCollection<TicketAttachmentDto>> GetAttachmentsAsync(int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var attachments = await connection.QueryAsync<TicketAttachmentDto>(new CommandDefinition(@"
            SELECT ID AS id,
                   File_Name AS name,
                   File_Size AS size,
                   File_Url AS url
            FROM Support_Ticket_Attachments
            WHERE Ticket_ID = @TicketId
              AND Is_Deleted = 0
            ORDER BY Created_At DESC",
            new { TicketId = ticketId },
            cancellationToken: cancellationToken));

        return attachments.ToList();
    }

    public async Task<IReadOnlyCollection<LinkedTaskDto>> GetLinkedTasksAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = _database.CreateConnection();
            var tasks = await connection.QueryAsync<LinkedTaskDto>(new CommandDefinition(@"
                SELECT
                    t.Id,
                    t.Title,
                    COALESCE(NULLIF(pc.ColumnName, ''), NULLIF(t.Status, '')) AS Status,
                    t.Priority,
                    t.Assignee,
                    t.ProductColumnId,
                    t.CreatedAt
                FROM SupportTicketTaskLinks l
                INNER JOIN Tasks t ON t.Id = l.TaskId AND t.ProductId = l.ProductId AND t.IsDeleted = 0
                LEFT JOIN ProductColumns pc ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
                WHERE l.ProductId = @ProductId
                  AND l.TicketId = @TicketId
                  AND l.IsDeleted = 0
                ORDER BY l.CreatedAt DESC",
                new { ProductId = productId, TicketId = ticketId },
                cancellationToken: cancellationToken));

            return tasks.ToList();
        }
        catch (DbException ex) when (ex.IsMissingObject())
        {
            return Array.Empty<LinkedTaskDto>();
        }
    }

    public Task<IReadOnlyDictionary<string, SupportTicketSlaPolicy>> GetSlaPoliciesAsync(int productId, CancellationToken cancellationToken = default)
        => SupportTicketSlaPolicyReader.ReadAsync(_database, productId, cancellationToken);

    private sealed class TicketDetailRow
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Status { get; set; } = "";
        public string Priority { get; set; } = "";
        public int FromDepartmentId { get; set; }
        public int ToDepartmentId { get; set; }
        public string? FromDepartmentName { get; set; }
        public int CreatedById { get; set; }
        public int? AssignedToId { get; set; }
        public DateTime CreatedAt { get; set; }
        // Support_Tickets.Updated_At is nullable (mail/imported rows); Dapper leaves DateTime.MinValue for NULL,
        // which broke SLA arithmetic and failed the whole list. Fall back to CreatedAt instead.
        public DateTime? UpdatedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DateTime? FirstOperationalResponseAt { get; set; }
        public string? CreatedByName { get; set; }
        public string? CreatedByAvatarUrl { get; set; }
        public string? AssignedUserName { get; set; }
        public string? AssignedUserAvatarUrl { get; set; }
    }

    private sealed class TicketResponseRow
    {
        public int Id { get; set; }
        public string Content { get; set; } = "";
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? AuthorName { get; set; }
        public string? AuthorAvatarUrl { get; set; }
        public string? AuthorDepartment { get; set; }
    }
}
