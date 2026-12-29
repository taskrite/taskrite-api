using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.ProductUserManagement.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.Infrastructure.ProductUserManagement;

public sealed partial class ProductUserManagementRepository : IProductUserManagementRepository
{
    private readonly TaskRiteDatabase _database;

    public ProductUserManagementRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> CanManageProductUsersAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        const string sql = @"
            SELECT COUNT(1)
            FROM dbo.Product_Users pu
            INNER JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
            WHERE pu.Product_ID = @ProductId
              AND pu.User_ID = @UserId
              AND (pu.IS_DELETED IS NULL OR pu.IS_DELETED = 0)
              AND pr.CanManageMembers = 1";

        await using var command = connection.CreateCommand(sql);
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);

        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    public async Task<string?> GetProductUserRoleAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var sql = $@"
            SELECT{_database.Dialect.Top("1")}pr.Name
            FROM dbo.Product_Users pu
            INNER JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
            WHERE pu.Product_ID = @ProductId
              AND pu.User_ID = @UserId
              AND (pu.IS_DELETED IS NULL OR pu.IS_DELETED = 0){_database.Dialect.Limit("1")}";

        await using var command = connection.CreateCommand(sql);
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task<string?> GetUserDisplayNameAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        const string sql = @"
            SELECT " + UserDisplayNameSql.Expression + @"
            FROM dbo.Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE u.ID = @UserId";

        await using var command = connection.CreateCommand(sql);
        command.AddParameter("@UserId", userId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task<ProductUserPermissionsDto?> GetProductUserPermissionsAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var sql = $@"
            SELECT{_database.Dialect.Top("1")}
                pu.Product_ID AS ProductId,
                pu.User_ID AS UserId,
                CAST(COALESCE(pup.Can_Delete_Tasks, 0) AS bit) AS CanDeleteTasks,
                CAST(COALESCE(pup.Can_Manage_Sprints, 0) AS bit) AS CanManageSprints,
                CAST(COALESCE(pup.Can_Edit_Other_Tasks, 0) AS bit) AS CanEditOtherTasks,
                CAST(COALESCE(pup.Can_Access_Delivery_Control, 0) AS bit) AS CanAccessDeliveryControl,
                CAST(COALESCE(pup.Can_Assign_Support_Tickets, 0) AS bit) AS CanAssignSupportTickets
            FROM dbo.Product_Users pu
            LEFT JOIN dbo.Product_User_Permissions pup
                ON pup.Product_ID = pu.Product_ID AND pup.User_ID = pu.User_ID
            WHERE pu.Product_ID = @ProductId
              AND pu.User_ID = @UserId
              AND (pu.IS_DELETED IS NULL OR pu.IS_DELETED = 0){_database.Dialect.Limit("1")}";

        await using var command = connection.CreateCommand(sql);
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return new ProductUserPermissionsDto
        {
            ProductId = reader.GetInt32(reader.GetOrdinal("ProductId")),
            UserId = reader.GetInt32(reader.GetOrdinal("UserId")),
            CanDeleteTasks = reader.GetBoolean(reader.GetOrdinal("CanDeleteTasks")),
            CanManageSprints = reader.GetBoolean(reader.GetOrdinal("CanManageSprints")),
            CanEditOtherTasks = reader.GetBoolean(reader.GetOrdinal("CanEditOtherTasks")),
            CanAccessDeliveryControl = reader.GetBoolean(reader.GetOrdinal("CanAccessDeliveryControl")),
            CanAssignSupportTickets = reader.GetBoolean(reader.GetOrdinal("CanAssignSupportTickets"))
        };
    }
}
