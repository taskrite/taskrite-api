using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.Departments.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.Infrastructure.Departments;

public sealed class DepartmentMemberRepository : IDepartmentMemberRepository
{
    private readonly TaskRiteDatabase _database;

    public DepartmentMemberRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyCollection<DepartmentUserDto>> GetUsersAsync(int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var rows = await connection.QueryAsync<DepartmentUserRow>(new CommandDefinition(@"
            SELECT
                du.ID,
                du.Department_ID AS DepartmentId,
                du.User_ID AS UserId,
                u.Username,
                u.Mail AS Email,
                du.Role,
                du.Is_Primary AS IsPrimary,
                du.Joined_Date AS JoinDate,
                up.Name,
                up.Surname,
                up.AvatarUrl
            FROM dbo.Department_Users du
            INNER JOIN dbo.Users u ON du.User_ID = u.ID
            LEFT JOIN dbo.User_Profiles up ON du.User_ID = up.User_ID
            WHERE du.Department_ID = @DepartmentId AND " + DepartmentMembershipSql.CurrentMemberPredicate + @" AND u.Is_Delete = 0
            ORDER BY CASE WHEN du.Joined_Date IS NULL THEN 1 ELSE 0 END, du.Joined_Date DESC, du.ID DESC",
            new { DepartmentId = departmentId },
            cancellationToken: cancellationToken));

        return rows.Select(row => new DepartmentUserDto
        {
            id = row.ID,
            departmentId = row.DepartmentId,
            userId = row.UserId,
            userName = row.GetDisplayName(),
            email = row.Email ?? "",
            role = row.Role ?? "Member",
            isPrimary = row.IsPrimary,
            avatarUrl = row.AvatarUrl,
            profileImageUrl = row.AvatarUrl,
            joinDate = row.JoinDate
        }).ToList();
    }

    public async Task<DepartmentMemberAuditSnapshot?> GetDepartmentMemberSnapshotAsync(int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var dialect = connection.Dialect();
        return await connection.QueryFirstOrDefaultAsync<DepartmentMemberAuditSnapshot>(new CommandDefinition($@"
            SELECT {dialect.Top("1")}
                du.User_ID AS UserId,
                du.Department_ID AS DepartmentId,
                {UserDisplayNameSql.Expression} AS DisplayName,
                NULLIF(u.Mail, '') AS Email,
                ISNULL(du.Role, 'Member') AS Role,
                du.Joined_Date AS JoinedDate
            FROM dbo.Department_Users du
            INNER JOIN dbo.Users u ON u.ID = du.User_ID
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE du.Department_ID = @DepartmentId AND du.User_ID = @UserId
            ORDER BY du.ID DESC{dialect.Limit("1")}",
            new { DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
    }

    public async Task<DepartmentMemberAuditSnapshot?> GetUserSnapshotAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<DepartmentMemberAuditSnapshot>(new CommandDefinition(@"
            SELECT
                u.ID AS UserId,
                0 AS DepartmentId,
                " + UserDisplayNameSql.Expression + @" AS DisplayName,
                NULLIF(u.Mail, '') AS Email,
                'Member' AS Role,
                CAST(NULL AS datetime2) AS JoinedDate
            FROM dbo.Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE u.ID = @UserId",
            new { UserId = userId },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> UserExistsAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.Users WHERE ID = @UserId AND Is_Delete = 0",
            new { UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> ProductUserExistsAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Product_Users
            WHERE Product_ID = @ProductId
              AND User_ID = @UserId
              AND (IS_DELETED = 0 OR IS_DELETED IS NULL)",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> DepartmentMemberRecordExistsAsync(int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Department_Users
            WHERE Department_ID = @DepartmentId AND User_ID = @UserId",
            new { DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> DeletedDepartmentMemberExistsAsync(int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Department_Users
            WHERE Department_ID = @DepartmentId AND User_ID = @UserId AND Is_Deleted = 1",
            new { DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> ActiveDepartmentMemberExistsAsync(int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Department_Users
            WHERE Department_ID = @DepartmentId AND User_ID = @UserId AND Is_Deleted = 0",
            new { DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task ReactivateDepartmentMemberAsync(int productId, int departmentId, int userId, bool isPrimary, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Department_Users
            SET Is_Deleted = 0, Is_Primary = 0, Joined_Date = {TurkeySqlTime.Now}
            WHERE Department_ID = @DepartmentId AND User_ID = @UserId",
            new { DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
        if (isPrimary)
            await SetPrimaryDepartmentAsync(connection, productId, departmentId, userId, cancellationToken);
    }

    public async Task AddDepartmentMemberAsync(int productId, int departmentId, int userId, string role, bool isPrimary, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.Department_Users
                (Department_ID, User_ID, Role, Is_Primary, Joined_Date, Is_Deleted)
            VALUES (@DepartmentId, @UserId, @Role, 0, {TurkeySqlTime.Now}, 0)",
            new { DepartmentId = departmentId, UserId = userId, Role = role },
            cancellationToken: cancellationToken));
        if (isPrimary)
            await SetPrimaryDepartmentAsync(connection, productId, departmentId, userId, cancellationToken);
    }

    public async Task SetPrimaryDepartmentAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await SetPrimaryDepartmentAsync(connection, productId, departmentId, userId, cancellationToken);
    }

    public async Task SetDepartmentMemberRoleAsync(int departmentId, int userId, string role, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Department_Users
            SET Role = @Role
            WHERE Department_ID = @DepartmentId AND User_ID = @UserId AND Is_Deleted = 0",
            new { DepartmentId = departmentId, UserId = userId, Role = role },
            cancellationToken: cancellationToken));
    }

    public async Task RemoveDepartmentMemberAsync(int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Department_Users
            SET Is_Deleted = 1
            WHERE Department_ID = @DepartmentId AND User_ID = @UserId",
            new { DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
    }

    /// <summary>One statement moves the mark, so there is never a moment without one. Nothing changes when the user has left the department.</summary>
    private static async Task SetPrimaryDepartmentAsync(DbConnection connection, int productId, int departmentId, int userId, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Department_Users
            SET Is_Primary = CASE WHEN Department_ID = @DepartmentId THEN 1 ELSE 0 END
            WHERE User_ID = @UserId
              AND Is_Deleted = 0
              AND Department_ID IN (SELECT ID FROM dbo.Departments WHERE Product_ID = @ProductId)
              AND EXISTS (SELECT 1 FROM dbo.Department_Users target WHERE target.Department_ID = @DepartmentId AND target.User_ID = @UserId AND target.Is_Deleted = 0)",
            new { ProductId = productId, DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
    }
}
