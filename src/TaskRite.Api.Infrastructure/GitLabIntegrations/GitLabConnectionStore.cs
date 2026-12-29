using System.Data.Common;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabConnectionStore : IGitLabConnectionStore
{
    private readonly TaskRiteDatabase _database;
    private readonly IGitLabTokenProtector _tokenProtector;
    private readonly IGitLabEgressPolicy _egress;

    public GitLabConnectionStore(IConfiguration configuration, IGitLabTokenProtector tokenProtector, IGitLabEgressPolicy egress)
    {
        _database = TaskRiteDatabase.From(configuration);
        _tokenProtector = tokenProtector;
        _egress = egress;
    }

    public async Task<List<ProductGitIntegrationDto>> GetProductConfigsAsync(int productId)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();

        const string sql = @"
                SELECT
                    Id,
                    ProductId,
                    Provider,
                    BaseUrl,
                    ProjectName,
                    ProjectId,
                    DefaultBranch,
                    IsActive,
                    CASE WHEN NULLIF(PersonalAccessToken, '') IS NULL THEN CAST(0 AS bit) ELSE CAST(1 AS bit) END AS HasToken
                FROM dbo.Product_Git_Integrations
                WHERE ProductId = @ProductId
                    AND Provider = 'gitlab'
                ORDER BY Id DESC";

        return (await connection.QueryAsync<ProductGitIntegrationDto>(sql, new { ProductId = productId })).ToList();
    }

    public async Task<ProductGitIntegrationRecord?> GetProductConfigWithTokenAsync(int productId, int? configId = null)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();

        var dialect = connection.Dialect();
        var sql = $@"
                SELECT {dialect.Top("1")}
                    Id,
                    ProductId,
                    Provider,
                    BaseUrl,
                    ProjectName,
                    ProjectId,
                    PersonalAccessToken, TokenProtectionVersion,
                    DefaultBranch,
                    IsActive
                FROM dbo.Product_Git_Integrations
                WHERE ProductId = @ProductId
                  AND Provider = 'gitlab'
                  AND (@ConfigId IS NULL OR Id = @ConfigId)
                ORDER BY
                  CASE WHEN @ConfigId IS NOT NULL AND Id = @ConfigId THEN 0 ELSE 1 END,
                  Id DESC{dialect.Limit("1")}";

        var config = await connection.QueryFirstOrDefaultAsync<ProductGitIntegrationRecord>(sql, new
        {
            ProductId = productId,
            ConfigId = configId
        });

        return UnprotectConfigToken(config);
    }

    public async Task DeleteProductConfigAsync(int productId, int configId)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();

        const string sql = @"
                DELETE FROM dbo.Product_Git_Integrations
                WHERE ProductId = @ProductId
                  AND Provider = 'gitlab'
                  AND Id = @ConfigId";

        await connection.ExecuteAsync(sql, new
        {
            ProductId = productId,
            ConfigId = configId
        });
    }

    public async Task SaveProductConfigsAsync(int productId, List<ProductGitIntegrationItemRequest> configs)
    {
        foreach (var item in configs)
            if (!(await _egress.ValidateAsync(item.BaseUrl, baseUrl: true)).IsAllowed)
                throw new OutboundEgressPolicyException();

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();

        try
        {
            var existingConfigs = await LockExistingConfigsAsync(connection, tx, productId);
            RequireOwnConfigsAndTokensForNewOrigins(configs, existingConfigs);

            foreach (var item in configs)
            {
                // The token is encrypted for one record id, so a new record first gets its id inside this
                // transaction. No credential is exposed or committed until encryption and the update both succeed.
                var integrationId = item.Id ?? await InsertConfigWithoutTokenAsync(connection, tx, productId, item);
                await UpdateConfigAsync(connection, tx, productId, integrationId, item);
            }

            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private static async Task<List<ProductGitIntegrationDto>> LockExistingConfigsAsync(DbConnection connection, DbTransaction tx, int productId)
        => (await connection.QueryAsync<ProductGitIntegrationDto>(
            $@"SELECT Id, BaseUrl, CAST(CASE WHEN NULLIF(PersonalAccessToken,'') IS NULL THEN 0 ELSE 1 END AS bit) HasToken
              FROM dbo.Product_Git_Integrations{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
              WHERE ProductId = @ProductId AND Provider = 'gitlab'
              ORDER BY Id{connection.Dialect().ForUpdate()}",
            new { ProductId = productId }, tx)).ToList();

    private static void RequireOwnConfigsAndTokensForNewOrigins(
        IEnumerable<ProductGitIntegrationItemRequest> configs,
        IReadOnlyCollection<ProductGitIntegrationDto> existingConfigs)
    {
        foreach (var item in configs.Where(item => item.Id.HasValue))
        {
            var previous = existingConfigs.SingleOrDefault(config => config.Id == item.Id)
                ?? throw new InvalidOperationException("GitLab configuration does not belong to this product.");
            if (previous.HasToken && GitLabTokenInput.IsUnchanged(item.PersonalAccessToken) && !GitLabEgressPolicy.SameOrigin(previous.BaseUrl, item.BaseUrl))
                throw new InvalidOperationException("Changing the GitLab origin requires a new token.");
        }
    }

    private static async Task<int> InsertConfigWithoutTokenAsync(DbConnection connection, DbTransaction tx, int productId, ProductGitIntegrationItemRequest item)
    {
        if (GitLabTokenInput.IsUnchanged(item.PersonalAccessToken))
            throw new InvalidOperationException("A new GitLab integration requires a token.");

        return await connection.QuerySingleAsync<int>($@"
                            INSERT INTO dbo.Product_Git_Integrations
                            (ProductId, Provider, BaseUrl, ProjectName, ProjectId, PersonalAccessToken, DefaultBranch, IsActive, CreatedAt, UpdatedAt)
                            VALUES (@ProductId, 'gitlab', @BaseUrl, @ProjectName, @ProjectId, NULL, @DefaultBranch, @IsActive, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}){connection.Dialect().ReturnIdentity()}",
            new
            {
                ProductId = productId,
                BaseUrl = NormalizeBaseUrl(item.BaseUrl),
                item.ProjectName,
                item.ProjectId,
                item.DefaultBranch,
                item.IsActive
            }, tx);
    }

    private async Task UpdateConfigAsync(DbConnection connection, DbTransaction tx, int productId, int integrationId, ProductGitIntegrationItemRequest item)
    {
        var protectedToken = ProtectForStorage(item.PersonalAccessToken, productId, integrationId, item.BaseUrl);

        await connection.ExecuteAsync($@"
                            UPDATE dbo.Product_Git_Integrations
                            SET BaseUrl = @BaseUrl,
                                ProjectName = @ProjectName,
                                ProjectId = @ProjectId,
                                PersonalAccessToken = CASE
                                    WHEN NULLIF(@PersonalAccessToken, '') IS NULL THEN PersonalAccessToken
                                    ELSE @PersonalAccessToken
                                END,
                                TokenProtectionVersion = CASE WHEN @PersonalAccessToken IS NULL THEN TokenProtectionVersion ELSE 3 END,
                                DefaultBranch = @DefaultBranch,
                                IsActive = @IsActive,
                                UpdatedAt = {TurkeySqlTime.Now}
                            WHERE Id = @Id
                              AND ProductId = @ProductId
                              AND Provider = 'gitlab'",
            new
            {
                Id = integrationId,
                ProductId = productId,
                BaseUrl = NormalizeBaseUrl(item.BaseUrl),
                ProjectName = TrimToNull(item.ProjectName),
                ProjectId = item.ProjectId.Trim(),
                PersonalAccessToken = protectedToken,
                DefaultBranch = TrimToNull(item.DefaultBranch),
                item.IsActive
            }, tx);
    }

    private static string NormalizeBaseUrl(string baseUrl) => baseUrl.Trim().TrimEnd('/');

    private static string? TrimToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Null keeps the stored token.</summary>
    private string? ProtectForStorage(string? personalAccessToken, int productId, int integrationId, string baseUrl)
        => GitLabTokenInput.IsUnchanged(personalAccessToken)
            ? null
            : _tokenProtector.Protect(personalAccessToken!.Trim(), productId, integrationId, baseUrl);

    private ProductGitIntegrationRecord? UnprotectConfigToken(ProductGitIntegrationRecord? config)
    {
        if (config == null)
            return null;
        if (string.IsNullOrWhiteSpace(config.PersonalAccessToken))
        {
            if (config.TokenProtectionVersion != null)
                throw new InvalidOperationException("GitLab credential could not be decrypted.");
            return config;
        }

        try
        {
            config.PersonalAccessToken = _tokenProtector.Unprotect(config.PersonalAccessToken, config.ProductId, config.Id, config.BaseUrl, config.TokenProtectionVersion);
            return config;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            // Without the inner exception: its text could describe the stored credential.
            throw new InvalidOperationException("GitLab credential could not be decrypted.");
        }
    }
}
