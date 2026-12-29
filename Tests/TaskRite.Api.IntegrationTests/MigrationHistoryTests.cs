using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.DatabaseMigrator;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>What the migrator records about its work, and what it does when the record and the database disagree.</summary>
public sealed class MigrationHistoryTests
{
    [Fact]
    public async Task Every_file_leaves_a_source_and_an_execution_record()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        await using var sql = await OpenAsync(database);

        var expected = MigrationDiscovery.Discover(MigratedDatabase.MigrationsDirectory)
            .Select(file => $"{file.MigrationId}:{file.Checksum}:{MigrationExecution.Resolve(file).ExecutionChecksum}");
        var recorded = await sql.QueryAsync<string>("""
            SELECT CONCAT(h.MigrationId, ':', h.Checksum, ':', e.ExecutionChecksum)
            FROM dbo.SchemaMigrations h
            JOIN dbo.SchemaMigrationExecutionsV1 e ON e.MigrationId = h.MigrationId AND e.SourceChecksum = h.Checksum
            ORDER BY h.MigrationId COLLATE Latin1_General_BIN2
            """);

        Assert.Equal(expected, recorded);
        await VerifyAsync(database);
    }

    [Theory]
    [InlineData("DELETE dbo.SchemaMigrationExecutionsV1 WHERE MigrationId = @last; DELETE dbo.SchemaMigrations WHERE MigrationId = @last", "is not applied")]
    [InlineData("DELETE dbo.SchemaMigrationExecutionsV1 WHERE MigrationId = @last", "execution record of a migration is missing")]
    [InlineData("UPDATE dbo.SchemaMigrationExecutionsV1 SET ExecutionChecksum = REPLICATE('0', 64) WHERE MigrationId = @last", "differs from the reviewed execution plan")]
    [InlineData("UPDATE dbo.SchemaMigrations SET Checksum = REPLICATE('0', 64) WHERE MigrationId = @last", "checksum differs")]
    [InlineData("INSERT dbo.SchemaMigrations VALUES ('9999_unknown', REPLICATE('0', 64), SYSUTCDATETIME(), 0)", "has no source file")]
    public async Task Verification_finds_a_history_that_does_not_match_the_files(string change, string expectedMessage)
    {
        await using var database = await MigratedDatabase.CreateAsync();
        await using var sql = await OpenAsync(database);
        await sql.ExecuteAsync(change, new { last = MigrationDiscovery.Discover(MigratedDatabase.MigrationsDirectory)[^1].MigrationId });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync(database));

        Assert.Contains(expectedMessage, error.Message);
    }

    [Fact]
    public async Task Tables_that_exist_without_a_record_are_not_created_again()
    {
        const int throughApiTesterTables = 56;
        var migrations = MigratedDatabase.CopyFirstMigrations(throughApiTesterTables);
        await using var database = await MigratedDatabase.CreateAsync(migrations);
        await using var sql = await OpenAsync(database);
        await sql.ExecuteAsync("""
            DELETE dbo.SchemaMigrationExecutionsV1 WHERE MigrationId = '0055_api_tester_canonical_schema';
            DELETE dbo.SchemaMigrations WHERE MigrationId = '0055_api_tester_canonical_schema';
            """);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => database.MigrateAsync(migrations));

        Assert.Contains("Unrecorded schema effects", error.Message);
        Assert.Contains("0055", error.Message);
        Assert.Equal(throughApiTesterTables - 1, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.SchemaMigrations"));
    }

    private static Task<SqlConnection> OpenAsync(MigratedDatabase database)
        => SqlServerIntegrationFixture.ForOwnedDocker(database.ConnectionString).OpenConnectionAsync();

    private static Task VerifyAsync(MigratedDatabase database)
        => MigrationRunner.VerifyAsync(database.ConnectionString, MigratedDatabase.MigrationsDirectory, CancellationToken.None);
}
