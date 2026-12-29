using System.Data;
using System.Diagnostics;
using Npgsql;

namespace TaskRite.DatabaseMigrator;

/// <summary>
/// Applies the files of database/postgresql/migrations in order. Every file runs in one transaction together with its
/// entry in the history table, so a failed file leaves nothing behind.
/// </summary>
public sealed class PostgreSqlMigrationRunner(TextWriter output)
{
    private const int MinimumServerVersion = 18;
    private const string LockSql = "SELECT pg_try_advisory_lock(hashtextextended('TaskRite:DatabaseMigrator', 0))";
    private const string HistoryTableSql = """
        CREATE SCHEMA IF NOT EXISTS dbo;
        CREATE TABLE IF NOT EXISTS dbo.SchemaMigrations (
          MigrationId varchar(200) COLLATE "C" NOT NULL,
          Checksum varchar(64) COLLATE "C" NOT NULL,
          AppliedAtUtc timestamp(0) DEFAULT (clock_timestamp() AT TIME ZONE 'UTC') NOT NULL,
          DurationMs integer NOT NULL,
          CONSTRAINT PK_SchemaMigrations PRIMARY KEY (MigrationId)
        );
        """;

    public async Task<int> RunAsync(MigrationOptions options, CancellationToken ct = default)
    {
        if (options.ReconcileDryRun)
            throw new InvalidOperationException("reconcile examines databases of older SQL Server installations; PostgreSQL has none.");
        // Outside the pool, so that closing the connection releases the lock.
        var target = new NpgsqlConnectionStringBuilder(options.ConnectionString) { Pooling = false };
        if (string.IsNullOrWhiteSpace(target.Database) || target.Database is "postgres" or "template0" or "template1")
            throw new InvalidOperationException("The connection string must name a database of its own for TaskRite.");
        var migrations = Discover(options.MigrationsDirectory);
        if (options.CreateDatabase)
            await CreateDatabaseAsync(target, ct);

        await using var connection = new NpgsqlConnection(target.ConnectionString);
        await connection.OpenAsync(ct);
        RequireSupportedVersion(connection);
        await using (var command = new NpgsqlCommand(LockSql, connection))
        {
            if (await command.ExecuteScalarAsync(ct) is not true)
                throw new InvalidOperationException("Another migrator is working on this database.");
        }

        var applied = await ReadHistoryAsync(connection, ct);
        RequireMatchingHistory(migrations, applied);
        foreach (var migration in migrations)
        {
            var isApplied = applied.ContainsKey(migration.MigrationId);
            if (options.StatusOnly)
                output.WriteLine($"{(isApplied ? "applied" : "pending")} {migration.MigrationId}");
            else if (isApplied)
                output.WriteLine($"skip {migration.MigrationId}");
            else
                await ApplyAsync(connection, migration, ct);
        }
        return 0;
    }

    /// <summary>Throws unless exactly the given migration files were applied, unchanged.</summary>
    public static async Task VerifyAsync(string connectionString, string migrationsDirectory, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        RequireSupportedVersion(connection);
        var migrations = Discover(migrationsDirectory);
        var applied = await ReadHistoryAsync(connection, ct);
        RequireMatchingHistory(migrations, applied);
        if (migrations.FirstOrDefault(migration => !applied.ContainsKey(migration.MigrationId)) is { } pending)
            throw new InvalidOperationException($"Migration '{pending.MigrationId}' is not applied.");
    }

    private static IReadOnlyList<MigrationFile> Discover(string directory)
    {
        var migrations = MigrationDiscovery.Discover(directory);
        return migrations.Count > 0 ? migrations : throw new InvalidOperationException("No migration files were found.");
    }

    private static void RequireSupportedVersion(NpgsqlConnection connection)
    {
        if (connection.PostgreSqlVersion.Major < MinimumServerVersion)
            throw new InvalidOperationException($"TaskRite needs PostgreSQL {MinimumServerVersion} or later; this server runs {connection.PostgreSqlVersion}.");
    }

    private async Task CreateDatabaseAsync(NpgsqlConnectionStringBuilder target, CancellationToken ct)
    {
        var maintenance = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = "postgres" };
        await using var connection = new NpgsqlConnection(maintenance.ConnectionString);
        await connection.OpenAsync(ct);
        await using var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname=@name)", connection);
        exists.Parameters.AddWithValue("name", target.Database!);
        if (await exists.ExecuteScalarAsync(ct) is not true)
        {
            using var builder = new NpgsqlCommandBuilder();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {builder.QuoteIdentifier(target.Database!)} ENCODING 'UTF8' TEMPLATE template0", connection);
            await create.ExecuteNonQueryAsync(ct);
        }
        output.WriteLine($"database ready Server={target.Host} Database={target.Database}");
    }

    private static async Task<IReadOnlyDictionary<string, string>> ReadHistoryAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using (var exists = new NpgsqlCommand("SELECT to_regclass('dbo.schemamigrations') IS NOT NULL", connection))
        {
            if (await exists.ExecuteScalarAsync(ct) is not true)
                return new Dictionary<string, string>();
        }

        var applied = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand("SELECT MigrationId, Checksum FROM dbo.SchemaMigrations", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            applied.Add(reader.GetString(0), reader.GetString(1));
        return applied;
    }

    private static void RequireMatchingHistory(IReadOnlyList<MigrationFile> migrations, IReadOnlyDictionary<string, string> applied)
    {
        var files = migrations.ToDictionary(migration => migration.MigrationId, StringComparer.Ordinal);
        foreach (var (id, checksum) in applied)
        {
            if (!files.TryGetValue(id, out var file))
                throw new InvalidOperationException($"The database contains migration '{id}', which this version of TaskRite does not know.");
            if (file.Checksum != checksum)
                throw new InvalidOperationException($"Migration '{id}' was changed after it was applied. Add a new migration instead.");
        }
    }

    private async Task ApplyAsync(NpgsqlConnection connection, MigrationFile migration, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await using (var history = new NpgsqlCommand(HistoryTableSql, connection, transaction))
            await history.ExecuteNonQueryAsync(ct);
        await using (var command = new NpgsqlCommand(migration.Sql, connection, transaction) { CommandTimeout = 0 })
            await command.ExecuteNonQueryAsync(ct);
        await using (var record = new NpgsqlCommand("INSERT INTO dbo.SchemaMigrations (MigrationId, Checksum, DurationMs) VALUES (@id, @checksum, @duration)", connection, transaction))
        {
            record.Parameters.AddWithValue("id", migration.MigrationId);
            record.Parameters.AddWithValue("checksum", migration.Checksum);
            record.Parameters.AddWithValue("duration", (int)watch.ElapsedMilliseconds);
            await record.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        output.WriteLine($"applied {migration.MigrationId} ({watch.ElapsedMilliseconds} ms)");
    }
}
