using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Infrastructure.ProductUserManagement;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class RoleUpdateConcurrencyTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Role_races_serialize_before_authorization_and_preserve_stale_contract()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new ProductUserManagementRepository(sql.Configuration);
        for (var i = 0; i < 10; i++)
        {
            await c.ExecuteAsync(
                "UPDATE dbo.Product_Users SET RoleId=5 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.MemberAUserId });
            var results = await Task.WhenAll(
                repo.UpdateProductUserRoleAsync(d.ProductAId, d.MemberAUserId, "Product Owner", d.ManagerAUserId, "Software Developer"),
                repo.UpdateProductUserRoleAsync(d.ProductAId, d.MemberAUserId, "Project Manager", d.ManagerAUserId, "Software Developer"))
                    .WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Single(results.Where(x => x));
            Assert.Equal(
                results[0] ? "Product Owner" : "Project Manager",
                await repo.GetProductUserRoleAsync(d.ProductAId, d.MemberAUserId));
        }
        Assert.False(await repo.UpdateProductUserRoleAsync(d.ProductAId, d.MemberAUserId, "CTO", d.ManagerAUserId, "Software Developer"));
        Assert.False(await repo.UpdateProductUserRoleAsync(d.ProductBId, d.OutsiderBUserId, "Software Developer", d.ManagerAUserId, "CTO"));
    }

    [Fact]
    public async Task Role_mutation_rechecks_actor_after_concurrent_revocation_commits()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new ProductUserManagementRepository(sql.Configuration);
        Task<bool> pending;
        await using (var tx = c.BeginTransaction())
        {
            await c.ExecuteAsync(
                "UPDATE dbo.Product_Users SET RoleId=5 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.ManagerAUserId },
                tx);
            pending = repo.UpdateProductUserRoleAsync(d.ProductAId, d.MemberAUserId, "CTO", d.ManagerAUserId, "Software Developer");
            await Task.Delay(150);
            Assert.False(pending.IsCompleted);
            await tx.CommitAsync();
        }
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal("Software Developer", await repo.GetProductUserRoleAsync(d.ProductAId, d.MemberAUserId));
    }

    [Fact]
    public async Task Failed_role_update_rolls_back_and_the_next_authorized_update_can_commit()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new ProductUserManagementRepository(sql.Configuration);
        var trigger = "W11_role_failure_" + d.RunKey;
        try
        {
            await c.ExecuteAsync($"""
                CREATE TRIGGER dbo.[{trigger}] ON dbo.Product_Users AFTER UPDATE AS BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted WHERE Product_ID={d.ProductAId} AND User_ID={d.MemberAUserId}) THROW 51011,
                    'Synthetic rollback probe',1;
                END
                """);
            var error = await Assert.ThrowsAsync<SqlException>(() => repo.UpdateProductUserRoleAsync(
                d.ProductAId,
                d.MemberAUserId,
                "Product Owner",
                d.ManagerAUserId,
                "Software Developer"));
            Assert.Equal(51011, error.Number);
            Assert.Equal("Software Developer", await repo.GetProductUserRoleAsync(d.ProductAId, d.MemberAUserId));
        }
        finally
        {
            await c.ExecuteAsync($"DROP TRIGGER IF EXISTS dbo.[{trigger}]");
        }
        Assert.True(await repo.UpdateProductUserRoleAsync(
            d.ProductAId,
            d.MemberAUserId,
            "Product Owner",
            d.ManagerAUserId,
            "Software Developer"));
    }

    [Fact]
    public async Task Authorized_role_update_succeeds_through_real_HTTP()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var host = await RoleEscalationAcceptanceTests.Host.Create(sql);
        using var client = await host.Client(d.ManagerAUserId, d.ManagerAUsername);
        using var response = await client.PutAsJsonAsync(
            "/api/ProductUserManagement",
            new { productId = d.ProductAId, userId = d.MemberAUserId, roleName = "Project Manager" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "Project Manager",
            await new ProductUserManagementRepository(sql.Configuration).GetProductUserRoleAsync(d.ProductAId, d.MemberAUserId));
    }

    [Fact]
    public async Task Migration_0055_preserves_legacy_data_completes_optional_columns_replays_and_rejects_drift()
    {
        var target = DockerTestEnvironment.NewDatabaseTarget("RoleSchema");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        try
        {
            var child = SqlServerIntegrationFixture.ForOwnedDocker(target.ConnectionString);
            await using var c = await child.OpenConnectionAsync();
            await c.ExecuteAsync("""
                CREATE TABLE dbo.Users(ID int NOT NULL PRIMARY KEY);
                CREATE TABLE dbo.Products(ID int NOT NULL PRIMARY KEY);
                INSERT dbo.Users
                VALUES(1);
                INSERT dbo.Products
                VALUES(1);
                """);
            var names = new[]
            {
                "API_Collections",
                "API_Request_Environments",
                "API_Request_Environment_Variables",
                "API_Request_Templates",
                "API_Request_Executions"
            };
            foreach (var line in await File.ReadAllLinesAsync("/fixtures/older-schema/additional-tables.sql"))
                if (names.Any(n => line.StartsWith("CREATE TABLE [dbo].[" + n + "] ", StringComparison.Ordinal)))
                    await c.ExecuteAsync(line);
            const string payload = "synthetic-legacy-migration-payload";
            await c.ExecuteAsync("""
                INSERT dbo.API_Request_Executions(ProductId,ExecutedBy,Method,URL,Headers,Response,CreatedAt,IsDeleted)
                VALUES(1,1,'GET','https://example.invalid/legacy','{}',@payload,GETDATE(),0)
                """, new { payload });
            var script = await File.ReadAllTextAsync("/work/database/migrations/0055_api_tester_canonical_schema.sql");
            async Task Apply()
            {
                await using var tx = c.BeginTransaction();
                await c.ExecuteAsync(script, transaction: tx);
                await tx.CommitAsync();
            }
            await Apply();
            var before = await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM sys.indexes
                WHERE object_id IN (SELECT object_id FROM sys.tables WHERE name LIKE 'API[_]%')
                """);
            await Apply();
            Assert.Equal(before, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM sys.indexes
                WHERE object_id IN (SELECT object_id FROM sys.tables WHERE name LIKE 'API[_]%')
                """));
            Assert.Equal(payload, await c.ExecuteScalarAsync<string>("SELECT Response FROM dbo.API_Request_Executions"));
            await c.ExecuteAsync("ALTER TABLE dbo.API_Request_Executions DROP COLUMN ResponseHeadersJson");
            await Apply();
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM sys.columns
                WHERE object_id=OBJECT_ID('dbo.API_Request_Executions') AND name='ResponseHeadersJson'
                """));
            await c.ExecuteAsync("ALTER TABLE dbo.API_Request_Executions ALTER COLUMN Method nvarchar(15) COLLATE Turkish_CI_AS NOT NULL");
            var mismatch = await Assert.ThrowsAsync<SqlException>(Apply);
            Assert.Equal(51055, mismatch.Number);
            Assert.Equal(payload, await c.ExecuteScalarAsync<string>("SELECT Response FROM dbo.API_Request_Executions"));
            await c.ExecuteAsync("ALTER TABLE dbo.API_Request_Executions ALTER COLUMN Method nvarchar(16) COLLATE Turkish_CI_AS NOT NULL");
            await Apply();
            await c.ExecuteAsync("CREATE UNIQUE INDEX W11_Unexpected ON dbo.API_Request_Executions(Method)");
            Assert.Equal(51055, (await Assert.ThrowsAsync<SqlException>(Apply)).Number);
            await c.ExecuteAsync("DROP INDEX W11_Unexpected ON dbo.API_Request_Executions");
            await c.ExecuteAsync("ALTER TABLE dbo.API_Request_Executions ADD CONSTRAINT W11_Unexpected CHECK(ResponseTime>=0)");
            Assert.Equal(51055, (await Assert.ThrowsAsync<SqlException>(Apply)).Number);
            await c.ExecuteAsync("ALTER TABLE dbo.API_Request_Executions DROP CONSTRAINT W11_Unexpected");
            await Apply();
            Assert.Equal(payload, await c.ExecuteScalarAsync<string>("SELECT Response FROM dbo.API_Request_Executions"));
        }
        finally
        {
            await DockerTestEnvironment.DropDatabaseAsync(target);
        }
    }
}
