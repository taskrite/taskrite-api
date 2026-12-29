using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Authorization;

public sealed class ProductAccessService : IProductAccessService
{
    private readonly TaskRiteDatabase _database;

    public ProductAccessService(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        // Never cached: access must end at once when a membership is revoked.
        await using var connection = _database.CreateConnection();
        return await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken);
    }

}
