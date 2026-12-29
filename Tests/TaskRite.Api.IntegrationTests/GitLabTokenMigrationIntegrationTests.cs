using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "GitLabTokenMigration")]
public sealed class GitLabTokenMigrationIntegrationTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Backfill_CAS_cannot_overwrite_concurrent_token_metadata_or_delete()
    {
        await using var tenants = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var db = await sql.OpenConnectionAsync();
        var protector = new GitLabTokenProtector(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Repeat((byte)41, 32).ToArray())
        }).Build());
        var id = await db.QuerySingleAsync<int>(@"
            INSERT dbo.Product_Git_Integrations(ProductId,Provider,BaseUrl,ProjectId,PersonalAccessToken)
            OUTPUT INSERTED.Id VALUES(@Product,'gitlab','https://gitlab.fixture.test','1',NULL)",
            new { Product = tenants.ProductAId });
        var initial = protector.Protect("synthetic-first", tenants.ProductAId, id, "https://gitlab.fixture.test");
        await db.ExecuteAsync(
            "UPDATE dbo.Product_Git_Integrations SET PersonalAccessToken=@initial,TokenProtectionVersion=3 WHERE Id=@id",
            new { initial, id });
        var store = new SqlGitLabTokenBackfillStore(new TaskRiteDatabase(DatabaseProvider.SqlServer, sql.ConnectionString));
        async Task<ProductGitIntegrationRecord> Snapshot() => await db.QuerySingleAsync<ProductGitIntegrationRecord>(
            """
            SELECT Id,ProductId,BaseUrl,PersonalAccessToken,TokenProtectionVersion,TokenRowVersion
            FROM dbo.Product_Git_Integrations
            WHERE Id=@id
            """, new { id });
        try
        {
            var old = await Snapshot();
            var encrypted = protector.Protect("synthetic-first", old.ProductId, old.Id, old.BaseUrl);
            var concurrent = protector.Protect("synthetic-concurrent", old.ProductId, old.Id, old.BaseUrl);
            await db.ExecuteAsync(
                "UPDATE dbo.Product_Git_Integrations SET PersonalAccessToken=@concurrent WHERE Id=@id",
                new { id, concurrent });
            Assert.False(await store.CompareExchangeAsync(old, encrypted, default));
            Assert.Equal(concurrent, (await Snapshot()).PersonalAccessToken);
            old = await Snapshot();
            await db.ExecuteAsync("UPDATE dbo.Product_Git_Integrations SET ProjectName='concurrent metadata' WHERE Id=@id", new { id });
            Assert.False(await store.CompareExchangeAsync(old, encrypted, default));
            old = await Snapshot();
            encrypted = protector.Protect(
                protector.Unprotect(old.PersonalAccessToken, old.ProductId, old.Id, old.BaseUrl, 3),
                old.ProductId,
                old.Id,
                old.BaseUrl);
            Assert.True(await store.CompareExchangeAsync(old, encrypted, default));
            var migrated = await Snapshot();
            Assert.Equal((byte)3, migrated.TokenProtectionVersion);
            Assert.DoesNotContain("synthetic-concurrent", migrated.PersonalAccessToken);
            Assert.Equal("synthetic-concurrent", protector.Unprotect(migrated.PersonalAccessToken, old.ProductId, old.Id, old.BaseUrl, 3));
            await db.ExecuteAsync("DELETE dbo.Product_Git_Integrations WHERE Id=@id", new { id });
            Assert.False(await store.CompareExchangeAsync(migrated, encrypted, default));
        }
        finally
        {
            await db.ExecuteAsync("DELETE dbo.Product_Git_Integrations WHERE Id=@id", new { id });
        }
    }
}
