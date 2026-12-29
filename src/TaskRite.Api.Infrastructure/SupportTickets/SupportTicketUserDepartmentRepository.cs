using Dapper;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketUserDepartmentRepository : ISupportTicketUserDepartmentRepository
{
    private readonly TaskRiteDatabase _database;

    public SupportTicketUserDepartmentRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<SupportTicketUserDepartmentResult> GetUserDepartmentAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var dialect = connection.Dialect();
        var row = await connection.QueryFirstOrDefaultAsync<DepartmentRow>(new CommandDefinition($@"
            SELECT {dialect.Top("1")} d.ID AS DepartmentId, d.Name AS Department, du.Role AS Role
            FROM Department_Users du
            INNER JOIN Departments d ON d.ID = du.Department_ID
            WHERE du.User_ID = @UserId
              AND du.Is_Deleted = 0
              AND d.Product_ID = @ProductId
              AND d.Is_Deleted = 0
            -- The primary department wins; otherwise the earliest membership, as on the dashboard.
            ORDER BY ISNULL(du.Is_Primary, 0) DESC,
                CASE WHEN du.Joined_Date IS NULL THEN 0 ELSE 1 END, du.Joined_Date ASC, du.ID ASC{dialect.Limit("1")}",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));

        return new SupportTicketUserDepartmentResult
        {
            DepartmentId = row?.DepartmentId,
            Department = row?.Department,
            Role = row is null ? null : DepartmentMemberRoles.Normalize(row.Role) ?? DepartmentMemberRoles.Member,
            Found = !string.IsNullOrWhiteSpace(row?.Department)
        };
    }

    private sealed class DepartmentRow
    {
        public int DepartmentId { get; set; }
        public string? Department { get; set; }
        public string? Role { get; set; }
    }
}

