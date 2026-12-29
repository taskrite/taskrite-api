using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

public sealed class ProductRoleRepository : IProductRoleRepository
{
    private readonly TaskRiteDatabase _database;

    public ProductRoleRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyCollection<ProductRoleDto>> GetRolesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var roles = await connection.QueryAsync<ProductRoleDto>(new CommandDefinition(@"
            SELECT
                Id,
                ""key"",
                Name,
                ISNULL(Description, '') AS Description,
                CanManageMembers,
                CanAccessDeliveryControl,
                CanAccessBilling,
                SortOrder,
                IsActive
            FROM dbo.ProductRoles
            WHERE IsActive = 1
            ORDER BY SortOrder, Id",
            cancellationToken: cancellationToken));

        return roles.ToList();
    }
}
