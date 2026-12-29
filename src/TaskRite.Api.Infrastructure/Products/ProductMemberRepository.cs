using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.Infrastructure.Products;

public sealed class ProductMemberRepository : IProductMemberRepository
{
    private readonly TaskRiteDatabase _database;

    public ProductMemberRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<ProductUserRoleDto?> GetUserRoleAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<ProductUserRoleDto>(new CommandDefinition(@"
            SELECT pu.User_ID AS UserId, pu.RoleId, pr.Name AS Role
            FROM dbo.Product_Users pu
            INNER JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
            WHERE pu.Product_ID = @ProductId
              AND pu.IS_DELETED = 0 AND ISNULL(pu.Status,1)=1 AND pr.IsActive=1
              AND EXISTS(SELECT 1 FROM dbo.Products p WHERE p.ID=pu.Product_ID AND p.Status=1 AND p.Deleted_At IS NULL)
              AND pu.User_ID = @UserId",
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyCollection<TeamMemberDto>> GetTeamAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var members = await connection.QueryAsync<TeamMemberDto>(new CommandDefinition(@"
            SELECT
                p.Owner_User_ID AS UserId,
                COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), ''), u.Username, 'Unknown') AS UserName,
                u.Mail AS Email,
                p.ID AS ProductId,
                1 AS RoleId,
                'CTO' AS RoleName,
                up.AvatarUrl AS AvatarUrl,
                up.AvatarUrl AS ProfileImageUrl
            FROM dbo.Products p
            INNER JOIN dbo.Users u ON u.ID = p.Owner_User_ID
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = p.Owner_User_ID
            WHERE p.ID = @ProductId AND p.Deleted_At IS NULL AND p.Owner_User_ID IS NOT NULL

            UNION ALL

            SELECT
                pu.User_ID AS UserId,
                COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), ''), u.Username, 'Unknown') AS UserName,
                u.Mail AS Email,
                p.ID AS ProductId,
                pu.RoleId AS RoleId,
                pr.Name AS RoleName,
                up.AvatarUrl AS AvatarUrl,
                up.AvatarUrl AS ProfileImageUrl
            FROM dbo.Products p
            JOIN dbo.Product_Users pu ON pu.Product_ID = p.ID
            INNER JOIN dbo.Users u ON u.ID = pu.User_ID
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = pu.User_ID
            INNER JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
            WHERE p.ID = @ProductId AND p.Deleted_At IS NULL
              AND (p.Owner_User_ID IS NULL OR pu.User_ID <> p.Owner_User_ID)
              AND pu.IS_DELETED = 0",
            new { ProductId = productId }, cancellationToken: cancellationToken));

        return members.ToList();
    }

    public async Task<IReadOnlyCollection<ProductUserOptionDto>> GetProductUsersAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var users = await connection.QueryAsync<ProductUserOptionDto>(new CommandDefinition(@"
            SELECT DISTINCT
                u.ID AS UserId,
                CASE WHEN up.Name IS NULL OR up.Surname IS NULL THEN u.Mail ELSE CONCAT(up.Name, ' ', up.Surname) END AS Name,
                up.AvatarUrl AS AvatarUrl,
                up.AvatarUrl AS ProfileImageUrl
            FROM dbo.Products p
            INNER JOIN dbo.Users u ON u.ID = p.Owner_User_ID
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE p.ID = @ProductId AND p.Deleted_At IS NULL AND p.Owner_User_ID IS NOT NULL

            UNION

            SELECT DISTINCT
                u.ID AS UserId,
                CASE WHEN up.Name IS NULL OR up.Surname IS NULL THEN u.Mail ELSE CONCAT(up.Name, ' ', up.Surname) END AS Name,
                up.AvatarUrl AS AvatarUrl,
                up.AvatarUrl AS ProfileImageUrl
            FROM dbo.Products p
            JOIN dbo.Product_Users pu ON pu.Product_ID = p.ID
            INNER JOIN dbo.Users u ON u.ID = pu.User_ID
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE p.ID = @ProductId AND p.Deleted_At IS NULL
              AND (p.Owner_User_ID IS NULL OR pu.User_ID <> p.Owner_User_ID)
              AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
            ORDER BY Name",
            new { ProductId = productId }, cancellationToken: cancellationToken));

        return users.ToList();
    }

    public async Task<string?> GetUserDisplayNameAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<string?>(new CommandDefinition(@"
            SELECT " + UserDisplayNameSql.Expression + @"
            FROM dbo.Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE u.ID = @UserId",
            new { UserId = userId }, cancellationToken: cancellationToken));
    }

    public async Task<bool> ActiveTeamMemberExistsAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(*)
            FROM Product_Users
            WHERE Product_ID = @ProductId AND User_ID = @UserId AND IS_DELETED = 0",
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken)) > 0;
    }

    /// <summary>Ends the membership together with everything granted through it; false for the owner, the manager and non-members.</summary>
    public async Task<bool> SoftDeleteTeamMemberAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        if (!await ProductMembershipMutationLock.TryAcquireAsync(transaction, productId, cancellationToken))
            return false;
        // The new manager of a product must stay a member, so the product must not change meanwhile.
        await AccessRowLocks.HoldAsync(transaction, productId, userId, cancellationToken);
        var rows = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE Product_Users
            SET IS_DELETED = 1,
                Updated_Date = {TurkeySqlTime.Now}
            WHERE Product_ID = @ProductId AND User_ID = @UserId
              AND NOT EXISTS (SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND (p.Owner_User_ID=@UserId OR p.Manager_User_ID=@UserId))",
            new { ProductId = productId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        if (rows == 0)
            return false;

        await ProductMemberGrants.RemoveAsync(connection, transaction, productId, userId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
