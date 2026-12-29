using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace TaskRite.DatabaseMigrator;

public sealed class MigrationRunner
{
    private const string HistoryTableSql = """
IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SchemaMigrations
    (
        MigrationId NVARCHAR(200) NOT NULL CONSTRAINT PK_SchemaMigrations PRIMARY KEY,
        Checksum CHAR(64) NOT NULL,
        AppliedAtUtc DATETIME2(0) NOT NULL CONSTRAINT DF_SchemaMigrations_AppliedAtUtc DEFAULT SYSUTCDATETIME(),
        DurationMs INT NOT NULL
    );
END;
""";

    private readonly TextWriter _output;

    public MigrationRunner(TextWriter output)
    {
        _output = output;
    }

    public async Task<int> RunAsync(MigrationOptions options, CancellationToken cancellationToken = default)
    {
        if ((options.StatusOnly || options.ReconcileDryRun) && options.CreateDatabase)
            throw new InvalidOperationException("Read-only management modes cannot create databases.");
        var builder = new SqlConnectionStringBuilder(options.ConnectionString);
        GuardTargetDatabase(builder.InitialCatalog);

        if (options.CreateDatabase)
        {
            await EnsureDatabaseExistsAsync(builder, cancellationToken);
        }

        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        await MigrationSafety.AcquireLockAsync(connection, cancellationToken);
        try
        {
            var applied = await LoadAppliedMigrationsAsync(connection, cancellationToken);
            var migrations = MigrationDiscovery.Discover(options.MigrationsDirectory);
            if (migrations.Count == 0)
                throw new InvalidOperationException("No migration files discovered; refusing an incomplete artifact.");
            if (options.ReconcileDryRun)
            {
                await ReconciliationAudit.WriteAsync(connection, migrations, applied, _output, cancellationToken);
                return 0;
            }
            // Complete preflight before history-table creation or ANY migration SQL.
            MigrationSafety.ValidateHistory(migrations, applied);
            var executionPlans = migrations.ToDictionary(f => f.MigrationId, MigrationExecution.Resolve, StringComparer.OrdinalIgnoreCase);
            await ValidateExecutionHistoryAsync(connection, executionPlans, applied, cancellationToken);
            if (options.StatusOnly)
            {
                WriteStatus(builder, migrations, applied);
                return 0;
            }
            var effects = await MigrationSafety.ReadEffectsAsync(connection, cancellationToken);
            MigrationSafety.ValidatePendingEffects(migrations, applied, effects);
            await EnsureHistoryTableAsync(connection, cancellationToken);
            foreach (var migration in migrations)
            {
                if (IsAlreadyApplied(migration, applied))
                {
                    _output.WriteLine($"skip {migration.MigrationId}");
                    continue;
                }
                await ApplyMigrationAsync(connection, migration, executionPlans[migration.MigrationId], cancellationToken);
            }
            return 0;
        }
        finally
        {
            await MigrationSafety.ReleaseLockAsync(connection);
        }
    }

    /// <summary>Throws unless every migration file, and nothing else, is recorded in the history of the database. It only reads.</summary>
    public static async Task VerifyAsync(string connectionString, string migrationsDirectory, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var migrations = MigrationDiscovery.Discover(migrationsDirectory);
        if (migrations.Count == 0)
            throw new InvalidOperationException("No migration files were found.");
        var applied = await LoadAppliedMigrationsAsync(connection, cancellationToken);
        MigrationSafety.ValidateHistory(migrations, applied);
        if (migrations.FirstOrDefault(migration => !applied.ContainsKey(migration.MigrationId)) is { } pending)
            throw new InvalidOperationException($"Migration '{pending.MigrationId}' is not applied.");

        var plans = migrations.ToDictionary(migration => migration.MigrationId, MigrationExecution.Resolve, StringComparer.OrdinalIgnoreCase);
        if (await ValidateExecutionHistoryAsync(connection, plans, applied, cancellationToken) != migrations.Count)
            throw new InvalidOperationException("The execution record of a migration is missing.");
    }

    /// <summary>Returns the number of recorded executions.</summary>
    private static async Task<int> ValidateExecutionHistoryAsync(SqlConnection connection, IReadOnlyDictionary<string, MigrationExecutionPlan> plans, IReadOnlyDictionary<string, string> applied, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "IF OBJECT_ID(N'dbo.SchemaMigrationExecutionsV1',N'U') IS NOT NULL SELECT MigrationId,SourceChecksum,ExecutionChecksum,PlanVersion FROM dbo.SchemaMigrationExecutionsV1";
        await using var reader = await command.ExecuteReaderAsync(ct);
        var executions = 0;
        while (await reader.ReadAsync(ct))
        {
            executions++;
            var id = reader.GetString(0);
            if (!applied.ContainsKey(id) || !plans.TryGetValue(id, out var plan) || reader.GetString(1) != plan.SourceChecksum || reader.GetString(2) != plan.ExecutionChecksum || reader.GetInt32(3) != 1)
                throw new InvalidOperationException("Migration execution history differs from the reviewed execution plan: " + id);
        }
        // Older deployments have no execution ledger. Do not backfill fabricated records or modify their immutable source history.
        return executions;
    }

    public static bool IsAlreadyApplied(MigrationFile migration, IReadOnlyDictionary<string, string> applied)
    {
        if (!applied.TryGetValue(migration.MigrationId, out var appliedChecksum))
        {
            return false;
        }

        if (!string.Equals(appliedChecksum, migration.Checksum, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Applied migration '{migration.MigrationId}' checksum differs from the migration file. Add a new migration instead of editing an applied migration.");
        }

        return true;
    }

    public static void GuardTargetDatabase(string databaseName)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            throw new InvalidOperationException("Connection string must specify Initial Catalog/Database.");
        }

        var forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "master",
            "model",
            "msdb",
            "tempdb"
        };

        if (forbidden.Contains(databaseName.Trim()))
        {
            throw new InvalidOperationException($"Refusing to migrate system database '{databaseName}'.");
        }
    }

    private async Task EnsureDatabaseExistsAsync(SqlConnectionStringBuilder targetBuilder, CancellationToken cancellationToken)
    {
        var databaseName = targetBuilder.InitialCatalog;
        var masterBuilder = new SqlConnectionStringBuilder(targetBuilder.ConnectionString)
        {
            InitialCatalog = "master"
        };

        await using var connection = new SqlConnection(masterBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
IF DB_ID(@DatabaseName) IS NULL
BEGIN
    DECLARE @Sql NVARCHAR(MAX) = N'CREATE DATABASE ' + QUOTENAME(@DatabaseName);
    EXEC sys.sp_executesql @Sql;
END;
""";
        command.Parameters.AddWithValue("@DatabaseName", databaseName);
        await command.ExecuteNonQueryAsync(cancellationToken);
        _output.WriteLine($"database ready Server={targetBuilder.DataSource} Database={databaseName}");
    }

    private static async Task EnsureHistoryTableAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        // Constant schema-management SQL with no user-controlled content.
        command.CommandText = HistoryTableSql; // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Dictionary<string, string>> LoadAppliedMigrationsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = "IF OBJECT_ID(N'dbo.SchemaMigrations',N'U') IS NOT NULL SELECT MigrationId, Checksum FROM dbo.SchemaMigrations";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        return result;
    }

    private async Task ApplyMigrationAsync(SqlConnection connection, MigrationFile migration, MigrationExecutionPlan plan, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        _output.WriteLine($"apply {migration.MigrationId}");

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var batch in SplitBatches(plan.Sql))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = batch;
                command.CommandTimeout = 120;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var guard = connection.CreateCommand())
            {
                guard.Transaction = transaction;
                guard.CommandText = "SELECT CASE WHEN @@TRANCOUNT=1 AND XACT_STATE()=1 THEN 1 ELSE 0 END";
                if (Convert.ToInt32(await guard.ExecuteScalarAsync(cancellationToken)) != 1)
                    throw new InvalidOperationException("Migration changed the runner transaction boundary; refusing history write.");
            }
            stopwatch.Stop();
            await using var recordCommand = connection.CreateCommand();
            recordCommand.Transaction = transaction;
            recordCommand.CommandText = """
INSERT INTO dbo.SchemaMigrations (MigrationId, Checksum, AppliedAtUtc, DurationMs)
VALUES (@MigrationId, @Checksum, SYSUTCDATETIME(), @DurationMs);
""";
            recordCommand.Parameters.AddWithValue("@MigrationId", migration.MigrationId);
            recordCommand.Parameters.AddWithValue("@Checksum", migration.Checksum);
            recordCommand.Parameters.AddWithValue("@DurationMs", (int)Math.Min(int.MaxValue, stopwatch.ElapsedMilliseconds));
            await recordCommand.ExecuteNonQueryAsync(cancellationToken);
            await using (var execution = connection.CreateCommand())
            {
                execution.Transaction = transaction;
                execution.CommandText = """
IF OBJECT_ID(N'dbo.SchemaMigrationExecutionsV1',N'U') IS NULL
 CREATE TABLE dbo.SchemaMigrationExecutionsV1(MigrationId nvarchar(200) NOT NULL PRIMARY KEY,SourceChecksum char(64) NOT NULL,ExecutionChecksum char(64) NOT NULL,PlanVersion int NOT NULL,ExecutedAtUtc datetime2 NOT NULL);
INSERT dbo.SchemaMigrationExecutionsV1 VALUES(@id,@source,@execution,1,SYSUTCDATETIME());
""";
                execution.Parameters.AddWithValue("@id", migration.MigrationId);
                execution.Parameters.AddWithValue("@source", plan.SourceChecksum);
                execution.Parameters.AddWithValue("@execution", plan.ExecutionChecksum);
                await execution.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            _output.WriteLine($"applied {migration.MigrationId} DurationMs={stopwatch.ElapsedMilliseconds}");
        }
        catch (Exception ex)
        {
            try
            { if (transaction.Connection is not null) await transaction.RollbackAsync(CancellationToken.None); }
            catch (SqlException) { /* Preserve the original failure; connection disposal is the final boundary. */ }
            catch (InvalidOperationException) { /* A script's explicit rollback may already have aborted it. */ }
            _output.WriteLine($"failed {migration.MigrationId}: {ex.GetType().Name}");
            throw;
        }
    }

    public static IReadOnlyList<string> SplitBatches(string sql)
    {
        var normalized = sql.Replace("\r\n", "\n");
        var batches = new List<string>();
        var current = new List<string>();

        foreach (var line in normalized.Split('\n'))
        {
            if (string.Equals(line.Trim(), "GO", StringComparison.OrdinalIgnoreCase))
            {
                AddBatch();
            }
            else
            {
                current.Add(line);
            }
        }

        AddBatch();
        return batches;

        void AddBatch()
        {
            var batch = string.Join(Environment.NewLine, current);
            if (!string.IsNullOrWhiteSpace(batch))
            {
                batches.Add(batch);
            }

            current.Clear();
        }
    }

    private void WriteStatus(SqlConnectionStringBuilder builder, IReadOnlyList<MigrationFile> migrations, IReadOnlyDictionary<string, string> applied)
    {
        _output.WriteLine($"target Server={builder.DataSource} Database={builder.InitialCatalog}");
        _output.WriteLine($"latest {migrations.LastOrDefault()?.MigrationId ?? "(none)"}");

        foreach (var migration in migrations)
        {
            var state = applied.ContainsKey(migration.MigrationId) ? "applied" : "pending";
            _output.WriteLine($"{state} {migration.MigrationId}");
        }
    }
}
