using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabIntegrationAccessRepository : IGitLabIntegrationAccessRepository
{
    private readonly TaskRiteDatabase _database;

    public GitLabIntegrationAccessRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM Product_Users pu
            INNER JOIN dbo.Products p ON p.ID = pu.Product_ID AND p.Deleted_At IS NULL
            WHERE pu.Product_ID = @ProductId
              AND pu.User_ID = @UserId
              AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));

        return count > 0;
    }
}
