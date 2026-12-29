using System.Reflection;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "Deployment")]
public sealed class DeploymentIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _sql;
    public DeploymentIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    [Fact]
    public async Task Graceful_stop_releases_lease_and_a_restarted_instance_can_acquire_it()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Deployment:Mode"] = "SaaS", ["ConnectionStrings:Default"] = _sql.ConnectionString }).Build();
        await using var first = new RealtimeSingleInstanceLease(config);
        await first.StartAsync(default);
        await first.EnsureAsync(default);
        await using var refused = new RealtimeSingleInstanceLease(config);
        await Assert.ThrowsAsync<InvalidOperationException>(() => refused.StartAsync(default));
        await first.StopAsync(default);
        await first.DisposeAsync();
        await using var restarted = new RealtimeSingleInstanceLease(config);
        await restarted.StartAsync(default);
        await restarted.EnsureAsync(default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.EnsureAsync(default));
    }

    [Fact]
    public async Task A_lost_connection_is_replaced_unless_another_instance_took_the_lease()
    {
        await using var database = await MigratedDatabase.CreateAsync("/work/database/migrations");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Deployment:Mode"] = "SaaS", ["ConnectionStrings:Default"] = database.ConnectionString }).Build();
        await using var sql = new SqlConnection(database.ConnectionString);
        await sql.OpenAsync();
        await using var first = new RealtimeSingleInstanceLease(config);
        // The test login may not end another session on the server, so the connection is closed underneath the lease.
        async Task Disconnect()
        {
            var connection = (SqlConnection)typeof(RealtimeSingleInstanceLease).GetField(
                "_connection",
                BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(first)!;
            await connection.CloseAsync();
            var free = false;
            for (var i = 0; i < 50 && !free; i++)
            {
                free = await sql.ExecuteScalarAsync<bool>(
                    "SELECT APPLOCK_TEST('public','TaskRite:SaaS:Realtime:SingleInstance:v1','Exclusive','Session')");
                if (!free)
                    await Task.Delay(100);
            }
            Assert.True(free);
        }
        await first.StartAsync(default);
        await Disconnect();
        await first.EnsureAsync(default);
        await using (var refused = new RealtimeSingleInstanceLease(config))
            await Assert.ThrowsAsync<InvalidOperationException>(() => refused.StartAsync(default));

        await Disconnect();
        await using (var second = new RealtimeSingleInstanceLease(config))
        {
            await second.StartAsync(default);
            await Assert.ThrowsAsync<InvalidOperationException>(() => first.EnsureAsync(default));
        }
        await first.EnsureAsync(default);
    }

    [Fact]
    public async Task Additive_migrations_are_idempotent_and_preserve_membership_and_encrypted_token_data()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var connection = await _sql.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var id = await connection.ExecuteScalarAsync<int>("""
            INSERT dbo.Product_Git_Integrations(ProductId,Provider,BaseUrl,ProjectId,PersonalAccessToken)
            VALUES(@Product,'gitlab','https://gitlab.fixture.test','1',NULL);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { Product = data.ProductAId }, tx);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GitLab:TokenProtection:EncryptionKeyId"] = "fixture",
            ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        }).Build();
        var marker = new GitLabTokenProtector(config)
            .Protect("encrypted-fixture-not-a-real-secret", data.ProductAId, id, "https://gitlab.fixture.test");
        await connection.ExecuteAsync("""
            UPDATE dbo.Product_Git_Integrations
            SET PersonalAccessToken=@marker,TokenProtectionVersion=3
            WHERE Id=@id
            """, new { marker, id }, tx);
        var count = await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.Product_Users WHERE Product_ID=@Product",
            new { Product = data.ProductAId },
            tx);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "database", "migrations")))
            root = root.Parent;
        Assert.NotNull(root);
        foreach (var name in new[]
        {
            "0023_product_membership_revocation_runtime_contract.sql",
            "0024_gitlab_integration_runtime_contract.sql"
        })
            for (var i = 0; i < 2; i++)
                await connection.ExecuteAsync(
                    await File.ReadAllTextAsync(Path.Combine(root!.FullName, "database", "migrations", name)),
                    transaction: tx);
        Assert.Equal(
            marker,
            await connection.ExecuteScalarAsync<string>(
                "SELECT PersonalAccessToken FROM dbo.Product_Git_Integrations WHERE Id=@id",
                new { id },
                tx));
        Assert.Equal(
            count,
            await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.Product_Users WHERE Product_ID=@Product",
                new { Product = data.ProductAId },
                tx));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.columns
            WHERE object_id=OBJECT_ID('dbo.Product_Users') AND name='Updated_Date'
            """, transaction: tx));
        await tx.RollbackAsync();
    }
}
