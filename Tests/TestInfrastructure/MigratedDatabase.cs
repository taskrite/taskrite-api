using Microsoft.Data.SqlClient;
using TaskRite.DatabaseMigrator;

namespace TaskRite.TestIsolation;

/// <summary>A new database built only by the migrator, for tests that need a genuine migration history.</summary>
public sealed class MigratedDatabase : IAsyncDisposable
{
    public const string MigrationsDirectory = "/work/database/migrations";

    private readonly SqlConnectionStringBuilder _target;

    private MigratedDatabase(SqlConnectionStringBuilder target) => _target = target;

    public string ConnectionString => _target.ConnectionString;

    public static async Task<MigratedDatabase> CreateAsync(string migrationsDirectory = MigrationsDirectory)
    {
        var target = DockerTestEnvironment.NewDatabaseTarget("Migrated");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        var database = new MigratedDatabase(target);
        try
        {
            await database.MigrateAsync(migrationsDirectory);
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public async Task MigrateAsync(string migrationsDirectory)
    {
        var options = new MigrationOptions { ConnectionString = ConnectionString, MigrationsDirectory = migrationsDirectory };
        if (await new MigrationRunner(TextWriter.Null).RunAsync(options) != 0)
            throw new InvalidOperationException("The migrations failed.");
    }

    /// <summary>Copies the first <paramref name="count"/> migrations to a new directory, as an older release had them.</summary>
    public static string CopyFirstMigrations(int count)
    {
        var target = Directory.CreateTempSubdirectory("TaskRite_Migrations_").FullName;
        foreach (var migration in MigrationDiscovery.Discover(MigrationsDirectory).Take(count))
            File.Copy(migration.Path, Path.Combine(target, Path.GetFileName(migration.Path)));
        return target;
    }

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await DockerTestEnvironment.DropDatabaseAsync(_target);
    }
}
