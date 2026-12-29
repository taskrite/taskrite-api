using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.DatabaseMigrator;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public class ConversionMigrationCompatibilityTests : IClassFixture<SqlServerIntegrationFixture>
{
    readonly SqlServerIntegrationFixture baseline;

    public ConversionMigrationCompatibilityTests(SqlServerIntegrationFixture baseline)
    {
        this.baseline = baseline;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpgradePreservesLegacyRowsAndRejectsIncompatibleSchemaWithoutOverwriting(bool incompatible)
    {
        var builder = DockerTestEnvironment.NewDatabaseTarget("ConversionUpgrade");
        await DockerTestEnvironment.CreateDatabaseAsync(builder);
        var isolated = SqlServerIntegrationFixture.ForOwnedDocker(builder.ConnectionString);
        var directory = Path.Combine(Path.GetTempPath(), "taskrite-conversion-migrations-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach (var path in Directory.GetFiles(ConversionSchemaIntegrationTests.Migrations, "*.sql")
            .Where(p => !Path.GetFileName(p).StartsWith("0031_")))
            File.Copy(path, Path.Combine(directory, Path.GetFileName(path)));
        try
        {
            await new MigrationRunner(TextWriter.Null).RunAsync(new()
            {
                ConnectionString = isolated.ConnectionString,
                MigrationsDirectory = directory,
                CreateDatabase = true
            });
            await using var c = await isolated.OpenConnectionAsync();
            if (incompatible)
            {
                await c.ExecuteAsync("""
                    CREATE TABLE SupportTicketTaskLinks(ProductId nvarchar(30) NOT NULL,TicketId int NOT NULL,TaskId int NOT NULL,
                        CreatedAt datetime2 NOT NULL,CreatedBy int NOT NULL,IsDeleted bit NOT NULL);
                    INSERT INTO SupportTicketTaskLinks
                    VALUES('legacy-marker',1,1,SYSUTCDATETIME(),1,0)
                    """);
                // A pre-existing unrecorded table is now refused BEFORE any migration SQL.
                await Assert.ThrowsAsync<InvalidOperationException>(() => new MigrationRunner(TextWriter.Null).RunAsync(new()
                {
                    ConnectionString = isolated.ConnectionString,
                    MigrationsDirectory = ConversionSchemaIntegrationTests.Migrations
                }));
                // Exercise the migration's own legacy guard separately, only in this disposable upgrade catalog.
                var error = await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync(File.ReadAllText(Path.Combine(
                    ConversionSchemaIntegrationTests.Migrations,
                    "0031_support_ticket_task_links_contract.sql"))));
                Assert.Equal(50311, error.Number);
                Assert.Equal("legacy-marker", await c.ExecuteScalarAsync<string>("SELECT ProductId FROM SupportTicketTaskLinks"));
                Assert.Equal(
                    0,
                    await c.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM SchemaMigrations WHERE MigrationId='0031_support_ticket_task_links_contract'"));
            }
            else
            {
                // Simulate the pre-existing legacy table, only in this upgrade catalog. The CLEAN acceptance never executes this DDL.
                await c.ExecuteAsync(
                    "CREATE TABLE SupportTicketTaskLinks(ProductId int NOT NULL,TicketId int NOT NULL,TaskId int NOT NULL,CreatedAt datetime NOT NULL,CreatedBy int NOT NULL,IsDeleted bit NOT NULL)");
                await using var scope = await ConversionSchemaIntegrationTests.ConversionScope.Create(isolated);
                await c.ExecuteAsync(
                    "INSERT INTO SupportTicketTaskLinks VALUES(@p,@ticket,@task,'2020-01-02',@u,0)",
                    new { p = scope.Data.ProductAId, ticket = scope.Ticket, task = scope.Data.ExistingTaskId, u = scope.Data.UserAId });
                await Assert.ThrowsAsync<InvalidOperationException>(() => new MigrationRunner(TextWriter.Null).RunAsync(new()
                {
                    ConnectionString = isolated.ConnectionString,
                    MigrationsDirectory = ConversionSchemaIntegrationTests.Migrations
                }));
                // Explicit fixture SQL proves legacy DDL compatibility; it is NOT history reconciliation.
                await c.ExecuteAsync(File.ReadAllText(Path.Combine(
                    ConversionSchemaIntegrationTests.Migrations,
                    "0031_support_ticket_task_links_contract.sql")));
                await Assert.ThrowsAsync<InvalidOperationException>(() => new MigrationRunner(TextWriter.Null).RunAsync(new()
                {
                    ConnectionString = isolated.ConnectionString,
                    MigrationsDirectory = ConversionSchemaIntegrationTests.Migrations
                }));
                Assert.Equal(
                    0,
                    await c.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM SchemaMigrations WHERE MigrationId='0031_support_ticket_task_links_contract'"));
                Assert.Equal(
                    new DateTime(2020, 1, 2),
                    await c.ExecuteScalarAsync<DateTime>(
                        "SELECT CreatedAt FROM SupportTicketTaskLinks WHERE TicketId=@id",
                        new { id = scope.Ticket }));
                var next = await scope.Convert();
                Assert.Equal(2, next.LinkedTasks.Count);
                // Scope owns only converted tasks; the original fixture owns the legacy task and its children.
                await c.ExecuteAsync("DELETE FROM SupportTicketTaskLinks WHERE TaskId=@id", new { id = scope.Data.ExistingTaskId });
            }
        }
        finally
        {
            await DockerTestEnvironment.DropDatabaseAsync(builder);
            var resolved = Path.GetFullPath(directory);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), resolved);
            Assert.StartsWith("taskrite-conversion-migrations-", Path.GetFileName(resolved));
            Directory.Delete(resolved, true);
        }
    }

    [Theory]
    [InlineData("TaskRite_Legacy")]
    [InlineData("master")]
    [InlineData("TaskRite_Staging")]
    [InlineData("TaskRite_Production")]
    [InlineData("TaskRite_Dev")]
    public void DestructiveCleanAcceptanceHelperRejectsUnownedCatalogs(string database)
    {
        var b = new SqlConnectionStringBuilder(baseline.ConnectionString) { InitialCatalog = database };
        Assert.Throws<InvalidOperationException>(() => SqlServerIntegrationFixture.ForOwnedCatalog(b.ConnectionString));
    }
}
