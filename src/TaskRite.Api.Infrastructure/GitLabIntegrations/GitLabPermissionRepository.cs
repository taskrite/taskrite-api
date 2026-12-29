using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabPermissionRepository : IGitLabPermissionRepository
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(15);

    private readonly TaskRiteDatabase _database;

    public GitLabPermissionRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> IsProductMemberAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<bool> IsProductGitLabAdministratorAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Products
            WHERE ID = @ProductId AND Deleted_At IS NULL
              AND (Owner_User_ID = @UserId OR Manager_User_ID = @UserId)",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> ConfigBelongsToProductAsync(int productId, int configId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Product_Git_Integrations
            WHERE Id = @ConfigId
              AND ProductId = @ProductId
              AND Provider = 'gitlab'",
            new { ProductId = productId, ConfigId = configId },
            cancellationToken: cancellationToken)) > 0;
    }

    public async Task<IReadOnlyCollection<int>> GetProductConfigIdsAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var ids = await connection.QueryAsync<int>(new CommandDefinition(@"
            SELECT Id
            FROM dbo.Product_Git_Integrations
            WHERE ProductId = @ProductId
              AND Provider = 'gitlab'
              AND IsActive = 1",
            new { ProductId = productId },
            cancellationToken: cancellationToken));
        return ids.ToList();
    }

    public Task<IReadOnlyDictionary<string, string>> GetProductPermissionStatesAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        return GetStatesAsync(productId, userId, null, cancellationToken);
    }

    public Task<IReadOnlyDictionary<string, string>> GetRepositoryPermissionStatesAsync(int productId, int userId, int configId, CancellationToken cancellationToken = default)
    {
        return GetStatesAsync(productId, userId, configId, cancellationToken);
    }

    public async Task SavePermissionStatesAsync(int productId, int userId, int? configId, IReadOnlyDictionary<string, string> states, int actorUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // The states are replaced as a whole, also when there are none yet.
        if (!await transaction.LockAsync($"TaskRite:GitLabPermissions:{productId}:{userId}", LockTimeout, cancellationToken))
            throw new TimeoutException("The GitLab permissions of the user are still being changed.");

        var deleteSql = configId.HasValue
            ? @"DELETE FROM dbo.GitLab_User_Permissions WHERE Product_ID = @ProductId AND User_ID = @UserId AND GitLab_Config_ID = @ConfigId"
            : @"DELETE FROM dbo.GitLab_User_Permissions WHERE Product_ID = @ProductId AND User_ID = @UserId AND GitLab_Config_ID IS NULL";

        await connection.ExecuteAsync(new CommandDefinition(deleteSql, new { ProductId = productId, UserId = userId, ConfigId = configId }, transaction, cancellationToken: cancellationToken));

        const string insertSql = @"
            INSERT INTO dbo.GitLab_User_Permissions
                (Product_ID, User_ID, GitLab_Config_ID, Permission_Key, Permission_State, Created_By, Created_At, Updated_By, Updated_At)
            VALUES
                (@ProductId, @UserId, @ConfigId, @Permission, @State, @ActorUserId, SYSUTCDATETIME(), @ActorUserId, SYSUTCDATETIME())";

        foreach (var pair in states)
        {
            await connection.ExecuteAsync(new CommandDefinition(insertSql, new
            {
                ProductId = productId,
                UserId = userId,
                ConfigId = configId,
                Permission = pair.Key,
                State = pair.Value,
                ActorUserId = actorUserId
            }, transaction, cancellationToken: cancellationToken));
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<IReadOnlyDictionary<string, string>> GetStatesAsync(int productId, int userId, int? configId, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        var sql = configId.HasValue
            ? @"
                SELECT Permission_Key AS PermissionKey, Permission_State AS PermissionState
                FROM dbo.GitLab_User_Permissions
                WHERE Product_ID = @ProductId
                  AND User_ID = @UserId
                  AND GitLab_Config_ID = @ConfigId"
            : @"
                SELECT Permission_Key AS PermissionKey, Permission_State AS PermissionState
                FROM dbo.GitLab_User_Permissions
                WHERE Product_ID = @ProductId
                  AND User_ID = @UserId
                  AND GitLab_Config_ID IS NULL";

        var rows = await connection.QueryAsync<GitLabPermissionStateRow>(new CommandDefinition(sql, new { ProductId = productId, UserId = userId, ConfigId = configId }, cancellationToken: cancellationToken));
        return rows
            .Where(row => !string.IsNullOrWhiteSpace(row.PermissionKey) && !string.IsNullOrWhiteSpace(row.PermissionState))
            .ToDictionary(row => row.PermissionKey, row => row.PermissionState, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class GitLabPermissionStateRow
    {
        public string PermissionKey { get; set; } = "";
        public string PermissionState { get; set; } = "";
    }
}
