using System.Data.Common;
using System.Text;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketListRepository : ISupportTicketListRepository
{
    private readonly TaskRiteDatabase _database;

    public SupportTicketListRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyCollection<int>> GetUserDepartmentsAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var departments = await connection.QueryAsync<int>(new CommandDefinition(@"
            SELECT du.Department_ID
            FROM Department_Users du
            INNER JOIN Departments d ON du.Department_ID = d.ID
            WHERE du.User_ID = @UserId
              AND du.Is_Deleted = 0
              AND d.Is_Deleted = 0
              AND d.Product_ID = @ProductId",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));

        return departments.ToList();
    }

    public async Task<SupportTicketListResult> ListAsync(int productId, SupportTicketListQuery query, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("ProductId", productId);
        parameters.Add("UserId", query.UserId);
        parameters.Add("Offset", (query.Page - 1) * query.PageSize);
        parameters.Add("PageSize", query.PageSize);

        if (query.Mode == SupportTicketListMode.Scoped)
            return await ListScopedAsync(connection, query, parameters, cancellationToken);

        var where = BuildWhereClause(query, parameters);
        var totalCount = 0;

        if (query.IncludeTotalCount)
        {
            totalCount = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM dbo.Support_Tickets_Interactive st" + where,
                parameters,
                cancellationToken: cancellationToken));
        }

        // The page is picked first, so the per-ticket SLA, response and attachment lookups below
        // (CHARINDEX over response bodies included) run for the page's rows only, not for every match.
        var rows = await connection.QueryAsync<TicketListRow>(new CommandDefinition($@"
            WITH PageIds AS (
                SELECT st.ID
                FROM dbo.Support_Tickets_Interactive st{where}
                ORDER BY st.Created_At DESC, st.ID DESC
                OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY)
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
                st.Created_By AS CreatedById,
                st.Assigned_To AS AssignedToId,
                st.Created_At AS CreatedAt,
                st.Updated_At AS UpdatedAt,
                st.Completed_At AS CompletedAt,
                {InteractiveTicketSlaSql.FirstResponseAt} AS FirstOperationalResponseAt,
                {SupportTicketUserNameSql.FullName("up")} AS FromUserName,
                up.AvatarUrl AS CreatedByAvatarUrl,
                {SupportTicketUserNameSql.FullName("aup")} AS AssignedUserName,
                aup.AvatarUrl AS AssignedUserAvatarUrl,
                (SELECT COUNT(*) FROM Support_Ticket_Responses
                 WHERE Ticket_ID = st.ID AND Is_Deleted = 0
                   AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(Content,'') COLLATE Latin1_General_100_CI_AS)=0) AS ResponseCount,
                (SELECT COUNT(*) FROM Support_Ticket_Attachments WHERE Ticket_ID = st.ID AND Is_Deleted = 0) AS AttachmentCount
            FROM PageIds page
            INNER JOIN dbo.Support_Tickets_Interactive st ON st.ID = page.ID
            LEFT JOIN Departments fd ON st.From_Department = fd.ID
            LEFT JOIN Departments td ON st.To_Department = td.ID
            LEFT JOIN Users u ON st.Created_By = u.ID
            LEFT JOIN User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN Users au ON st.Assigned_To = au.ID
            LEFT JOIN User_Profiles aup ON aup.User_ID = au.ID
            ORDER BY st.Created_At DESC, st.ID DESC",
            parameters,
            cancellationToken: cancellationToken));

        return new SupportTicketListResult
        {
            Tickets = rows.Select(MapTicket).ToList(),
            TotalCount = totalCount,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    /// <summary>
    /// The queue view: one page of the selected scope plus the counts of all scopes. The counts ignore the scope,
    /// which is applied inside <see cref="SupportTicketQueueSql"/>; search, status and priority filter both.
    /// </summary>
    private static async Task<SupportTicketListResult> ListScopedAsync(
        DbConnection connection, SupportTicketListQuery query, DynamicParameters parameters, CancellationToken cancellationToken)
    {
        parameters.Add("DepartmentIds", query.DepartmentIds);
        var sql = SupportTicketQueueSql.Build(connection.Dialect(), query, BuildWhereClause(query, parameters), parameters);
        using var batch = await connection.QueryMultipleAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
        var summary = await batch.ReadSingleAsync<SupportTicketQueueSummary>();
        var rows = await batch.ReadAsync<TicketListRow>();
        return new SupportTicketListResult
        {
            Tickets = rows.Select(MapTicket).ToList(),
            TotalCount = summary.FilteredCount,
            Summary = summary,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public Task<IReadOnlyDictionary<string, SupportTicketSlaPolicy>> GetSlaPoliciesAsync(int productId, CancellationToken cancellationToken = default)
        => SupportTicketSlaPolicyReader.ReadAsync(_database, productId, cancellationToken);

    private static string BuildWhereClause(SupportTicketListQuery query, DynamicParameters parameters)
    {
        var where = new StringBuilder(" WHERE st.Product_ID = @ProductId AND " + InteractiveTicketAuthorization.VisiblePredicate);

        if (query.Statuses.Count > 0)
        {
            parameters.Add("Statuses", query.Statuses);
            where.Append(" AND st.Status IN @Statuses");
        }

        if (!string.Equals(query.Priority, "all", StringComparison.OrdinalIgnoreCase))
        {
            parameters.Add("Priority", query.Priority);
            where.Append(" AND st.Priority = @Priority");
        }

        if (query.ExactDepartmentId.HasValue)
        {
            parameters.Add("DepartmentId", query.ExactDepartmentId.Value);
            where.Append(" AND (st.From_Department = @DepartmentId OR st.To_Department = @DepartmentId)");
            return where.ToString();
        }

        if (query.DepartmentIds.Count == 0)
        {
            where.Append(" AND (st.Created_By = @UserId OR st.Assigned_To = @UserId)");
            return where.ToString();
        }

        parameters.Add("DepartmentIds", query.DepartmentIds);
        where.Append(query.Mode switch
        {
            SupportTicketListMode.FromDepartments => " AND st.From_Department IN @DepartmentIds",
            SupportTicketListMode.ToDepartments => " AND st.To_Department IN @DepartmentIds",
            SupportTicketListMode.Scoped => " AND (st.From_Department IN @DepartmentIds OR st.To_Department IN @DepartmentIds)",
            _ => " AND (st.From_Department IN @DepartmentIds OR st.To_Department IN @DepartmentIds OR st.Created_By = @UserId OR st.Assigned_To = @UserId)"
        });
        return where.ToString();
    }

    private static TicketListItemDto MapTicket(TicketListRow row)
    {
        return new TicketListItemDto
        {
            id = row.Id,
            title = row.Title,
            description = row.Description,
            status = row.Status,
            priority = row.Priority,
            fromDepartmentId = row.FromDepartmentId,
            toDepartmentId = row.ToDepartmentId,
            fromDepartment = row.FromDepartment,
            toDepartment = row.ToDepartment,
            createdBy = new TicketUserMiniDto
            {
                id = row.CreatedById,
                name = string.IsNullOrWhiteSpace(row.FromUserName) ? "Unknown" : row.FromUserName,
                avatarUrl = row.CreatedByAvatarUrl,
                profileImageUrl = row.CreatedByAvatarUrl
            },
            assignedTo = row.AssignedToId.HasValue
                ? new TicketUserMiniDto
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
            completedAt = row.CompletedAt,
            responseCount = row.ResponseCount,
            attachmentCount = row.AttachmentCount
        };
    }

    private sealed class TicketListRow
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Status { get; set; } = "";
        public string Priority { get; set; } = "";
        public int FromDepartmentId { get; set; }
        public int ToDepartmentId { get; set; }
        public string? FromDepartment { get; set; }
        public string? ToDepartment { get; set; }
        public int CreatedById { get; set; }
        public int? AssignedToId { get; set; }
        public DateTime CreatedAt { get; set; }
        // Support_Tickets.Updated_At is nullable (mail/imported rows); Dapper leaves DateTime.MinValue for NULL,
        // which broke SLA arithmetic and failed the whole list. Fall back to CreatedAt instead.
        public DateTime? UpdatedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DateTime? FirstOperationalResponseAt { get; set; }
        public string? FromUserName { get; set; }
        public string? CreatedByAvatarUrl { get; set; }
        public string? AssignedUserName { get; set; }
        public string? AssignedUserAvatarUrl { get; set; }
        public int ResponseCount { get; set; }
        public int AttachmentCount { get; set; }
    }
}
