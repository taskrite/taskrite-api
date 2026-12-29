using Microsoft.Data.SqlClient;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.DatabaseMigrator.Tests;

public sealed class CatalogUpgradeSqlTests
{
    [Fact]
    public async Task Upgrade_of_an_older_installation_keeps_its_rows_and_history()
    {
        const int olderRelease = 44;
        await using var database = await MigratedDatabase.CreateAsync(MigratedDatabase.CopyFirstMigrations(olderRelease));
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await DockerTestEnvironment.VerifyActualAsync(connection);
        var before = await HistoryAsync(connection);
        await using (var insert = new SqlCommand("""
            INSERT dbo.Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name, Is_Active)
            VALUES ('upgrade.example.invalid', 2525, 'synthetic', 'not-a-credential', 0, 'synthetic@example.invalid',
                'Kept by the upgrade', 1)
            """, connection))
            await insert.ExecuteNonQueryAsync();

        await database.MigrateAsync(MigratedDatabase.MigrationsDirectory);

        var after = await HistoryAsync(connection);
        Assert.Equal(olderRelease, before.Count);
        Assert.Equal(before, after.Take(olderRelease));
        Assert.Equal(
            MigrationDiscovery.Discover(MigratedDatabase.MigrationsDirectory).Select(file => $"{file.MigrationId}:{file.Checksum}"),
            after);
        await using (var count = new SqlCommand("""
            SELECT COUNT(*)
            FROM dbo.Smtp_Settings
            WHERE Host = 'upgrade.example.invalid' AND From_Name = 'Kept by the upgrade'
            """, connection))
            Assert.Equal(1, Convert.ToInt32(await count.ExecuteScalarAsync()));

        await database.MigrateAsync(MigratedDatabase.MigrationsDirectory);
        Assert.Equal(after, await HistoryAsync(connection));
    }

    private static async Task<List<string>> HistoryAsync(SqlConnection connection)
    {
        await using var command = new SqlCommand("SELECT MigrationId, Checksum FROM dbo.SchemaMigrations ORDER BY MigrationId", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var history = new List<string>();
        while (await reader.ReadAsync())
            history.Add($"{reader.GetString(0)}:{reader.GetString(1)}");
        return history;
    }
}
