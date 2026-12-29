using System.Data.Common;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskConcurrencyException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
}

public static class TaskConcurrency
{
    public const string Flag = "Tasks:GlobalConcurrency:Enabled";
    // Some discovered writers are safely blocked, not adopted. Never advertise global readiness.
    public static bool AllWritersAdopted => TaskWriterCoverage.AllRequiredWritersAdopted;

    // The guards in the database must be exactly the ones this code was written against. The hashes are those of the SQL Server triggers.
    private static readonly Dictionary<string, ExpectedTrigger> ExpectedTriggers = new()
    {
        ["TR_Tasks_CAS_CreateV1"] = new("Tasks", "0A00D31EEE4815CA494301458D5A29B170C08D26B1B477418477F0CE9CB42954"),
        ["TR_Tasks_CAS_WriteV1"] = new("Tasks", "D74B5CF590D482930A210B993FF28CEBA5BF6E176BDA7F654C27076A6C773F36"),
        ["TR_TaskSprintAssignments_CAS_V1"] = new("TaskSprintAssignments", "ABE68BF162C4E0A66849BF453D7C34DC1B646084E200A937472B5A13030B8BC3"),
    };
    private static readonly Dictionary<string, string> ExpectedPolicyChecks = new()
    {
        ["CK_TaskConcurrencyPolicyV1_Id"] = "ID=1",
        ["CK_TaskConcurrencyPolicyV1_Version"] = "CONTRACTVERSION=1",
    };

    public static bool Enabled(IConfiguration configuration)
    {
        var value = configuration[Flag];
        if (value is null)
            return false;
        if (!bool.TryParse(value, out var enabled))
            throw new TaskConcurrencyException(503, "task_concurrency_configuration_invalid");
        return enabled;
    }

    /// <summary>The Revision select-list column, followed by a comma.</summary>
    public static string Projection(IConfiguration configuration, string alias = "t") => Enabled(configuration)
        ? $"{SqlDialect.For(TaskRiteDatabase.ProviderOf(configuration)).VersionText(alias + ".ConcurrencyVersion")} AS Revision,"
        : "CAST(NULL AS varchar(18)) AS Revision,";

    /// <summary>What a query with GROUP BY needs for <see cref="Projection"/>.</summary>
    public static string GroupBy(IConfiguration configuration) => Enabled(configuration) ? "t.ConcurrencyVersion," : "";

    public static OperationResult<T> Failure<T>(TaskConcurrencyException ex) => ex.Status switch
    {
        401 => OperationResult<T>.Unauthorized(),
        400 => OperationResult<T>.Validation(ex.Message),
        403 => OperationResult<T>.Forbidden(),
        404 => OperationResult<T>.NotFound(),
        409 => OperationResult<T>.Conflict("Task changed; reload before applying your changes.", ex.Message is "task_revision_conflict" or "task_deleted" ? ex.Message : null),
        428 => OperationResult<T>.PreconditionRequired("ExpectedRevision is required; reload the task.", "task_revision_required"),
        _ => OperationResult<T>.ServiceUnavailable("Task concurrency capability unavailable.")
    };

    public static async Task<bool> CheckSchemaAsync(DbConnection connection, CancellationToken ct = default, DbTransaction? tx = null)
    {
        // Checked on every call. No cache or stale schema window.
        var d = connection.Dialect();
        var guarded = d.Provider == DatabaseProvider.PostgreSql
            ? await HasPostgreSqlGuardsAsync(connection, ct, tx)
            : await HasSqlServerGuardsAsync(connection, ct, tx);
        // Inside a transaction the policy stays as it is until the end.
        return guarded && await connection.ExecuteScalarAsync<bool>(new CommandDefinition($@"
SELECT CAST(CASE WHEN EXISTS(
 SELECT 1 FROM dbo.TaskConcurrencyPolicyV1{d.Hint("HOLDLOCK")} WHERE Id=1 AND Enforced=1 AND ContractVersion=1{(tx is null ? "" : d.ForShare())}
) THEN 1 ELSE 0 END AS bit)", transaction: tx, commandTimeout: 5, cancellationToken: ct));
    }

    // The migrator checks the content of the schema; here it is enough that no guard is missing, replaced or disabled.
    private static Task<bool> HasPostgreSqlGuardsAsync(DbConnection connection, CancellationToken ct, DbTransaction? tx)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('dbo.tasks') AND attname = 'concurrencyversion' AND atttypid = 'bytea'::regtype AND attnotnull)
              AND to_regclass('dbo.taskconcurrencypolicyv1') IS NOT NULL
              AND NOT EXISTS (
                SELECT 1 FROM (VALUES
                  ('dbo.tasks', 'tr_tasks_version', 'set_task_version'),
                  ('dbo.tasks', 'tr_tasks_cas_createv1', 'guard_task_create'),
                  ('dbo.tasks', 'tr_tasks_cas_updatev1', 'guard_task_write'),
                  ('dbo.tasks', 'tr_tasks_cas_deletev1', 'guard_task_write'),
                  ('dbo.tasksprintassignments', 'tr_tasksprintassignments_cas_insertv1', 'guard_sprint_membership'),
                  ('dbo.tasksprintassignments', 'tr_tasksprintassignments_cas_updatev1', 'guard_sprint_membership'),
                  ('dbo.tasksprintassignments', 'tr_tasksprintassignments_cas_deletev1', 'guard_sprint_membership')
                ) expected(table_name, trigger_name, function_name)
                WHERE NOT EXISTS (
                  SELECT 1 FROM pg_trigger tr JOIN pg_proc f ON f.oid = tr.tgfoid
                  WHERE tr.tgrelid = to_regclass(expected.table_name) AND tr.tgname = expected.trigger_name AND tr.tgenabled = 'O'
                    AND f.proname = expected.function_name AND f.pronamespace = 'dbo'::regnamespace))
            """, transaction: tx, commandTimeout: 5, cancellationToken: ct));

    private static async Task<bool> HasSqlServerGuardsAsync(DbConnection connection, CancellationToken ct, DbTransaction? tx)
    {
        // SQL Server only: its catalog views.
        using var metadata = await connection.QueryMultipleAsync(new CommandDefinition(@"
SELECT CAST(CASE WHEN
 EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.Tasks') AND name='ConcurrencyVersion' AND system_type_id=189 AND max_length=8 AND is_nullable=0 AND is_computed=0)
 AND EXISTS(SELECT 1 FROM sys.tables WHERE object_id=OBJECT_ID('dbo.TaskConcurrencyPolicyV1') AND temporal_type=0 AND is_memory_optimized=0)
 AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID('dbo.TaskConcurrencyPolicyV1'))=3
 AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.TaskConcurrencyPolicyV1') AND name='Id' AND system_type_id=56 AND is_nullable=0 AND is_identity=0 AND is_computed=0)
 AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.TaskConcurrencyPolicyV1') AND name='Enforced' AND system_type_id=104 AND is_nullable=0 AND is_computed=0)
 AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.TaskConcurrencyPolicyV1') AND name='ContractVersion' AND system_type_id=56 AND is_nullable=0 AND is_computed=0)
 AND EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
 WHERE i.object_id=OBJECT_ID('dbo.TaskConcurrencyPolicyV1') AND i.name='PK_TaskConcurrencyPolicyV1' AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.ignore_dup_key=0 AND i.has_filter=0 AND c.name='Id' AND k.key_ordinal=1
 AND (SELECT COUNT(*) FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id)=1)
 THEN 1 ELSE 0 END AS bit);

SELECT name AS Name,definition AS Definition,is_disabled AS Disabled,is_not_trusted AS Untrusted,is_not_for_replication AS Replicated
FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.TaskConcurrencyPolicyV1');

SELECT tr.name AS Name,OBJECT_NAME(tr.parent_id) AS ParentTable,tr.is_disabled AS Disabled,tr.is_instead_of_trigger AS InsteadOf,
m.uses_ansi_nulls AS AnsiNulls,m.uses_quoted_identifier AS QuotedIdentifier,m.execute_as_principal_id AS ExecuteAs,
CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),REPLACE(m.definition,CHAR(13)+CHAR(10),CHAR(10)))),2) AS Hash
FROM sys.triggers tr LEFT JOIN sys.sql_modules m ON m.object_id=tr.object_id
WHERE tr.object_id IN(OBJECT_ID('dbo.TR_Tasks_CAS_CreateV1'),OBJECT_ID('dbo.TR_Tasks_CAS_WriteV1'),OBJECT_ID('dbo.TR_TaskSprintAssignments_CAS_V1'))", transaction: tx, commandTimeout: 5, cancellationToken: ct));
        var valid = await metadata.ReadSingleAsync<bool>();
        var checks = (await metadata.ReadAsync<CheckDefinition>()).ToArray();
        var triggers = (await metadata.ReadAsync<TriggerDefinition>()).ToArray();
        if (!valid)
            return false;
        if (checks.Length != ExpectedPolicyChecks.Count || !checks.All(IsExpected))
            return false;
        return triggers.Length == ExpectedTriggers.Count && triggers.All(IsExpected);
    }

    private static bool IsExpected(CheckDefinition check) =>
        !check.Disabled && !check.Untrusted && !check.Replicated
        && ExpectedPolicyChecks.TryGetValue(check.Name, out var definition)
        // SQL Server stores the expression with its own spacing, brackets and parentheses.
        && Regex.Replace(check.Definition, @"[\s\[\]()]", "").ToUpperInvariant() == definition;

    private static bool IsExpected(TriggerDefinition trigger) =>
        !trigger.Disabled && !trigger.InsteadOf
        && trigger.AnsiNulls && trigger.QuotedIdentifier && !trigger.ExecuteAs.HasValue
        && ExpectedTriggers.TryGetValue(trigger.Name, out var expected)
        && trigger.Hash == expected.Hash && trigger.ParentTable == expected.ParentTable;

    /// <summary>
    /// Locks the task, repeats the permission check inside the transaction and compares the caller's revision with
    /// the stored one. Every task write calls this first. Does nothing while task concurrency is disabled.
    /// </summary>
    public static async Task ArmAsync(IConfiguration configuration, DbConnection connection, DbTransaction tx, int taskId, int userId, string? expected, bool deleting = false)
    {
        if (!Enabled(configuration))
        {
            if (expected is not null)
                throw new TaskConcurrencyException(503, "task_concurrency_disabled");
            return;
        }
        if (!await CheckSchemaAsync(connection, tx: tx))
            throw new TaskConcurrencyException(503, "task_concurrency_schema_unavailable");
        var d = connection.Dialect();
        // On PostgreSQL the row locks below do the same: the task FOR UPDATE, the access rows FOR SHARE.
        if (d.Provider == DatabaseProvider.SqlServer)
            await connection.ExecuteAsync("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE", transaction: tx, commandTimeout: 5);
        var scope = await connection.QuerySingleOrDefaultAsync<TaskScope>($@"
SELECT ProductId,ConcurrencyVersion AS Version,IsDeleted FROM dbo.Tasks{d.Hint("UPDLOCK,HOLDLOCK")}
WHERE Id=@taskId AND (IsDeleted=0 OR @deleting=1){d.ForUpdate()}", new { taskId, deleting }, tx, commandTimeout: 5);
        if (scope is null)
            throw new TaskConcurrencyException(404, "task_not_found");
        // The access check locks the user's row, so the user is still active at commit.
        if (!await TaskAccessPolicy.HasProductAccessAsync(connection, scope.ProductId, userId, transaction: tx)
            || !await IsActiveUserAsync(connection, tx, userId))
            throw new TaskConcurrencyException(403, "task_forbidden");
        var allowed = deleting
            ? await TaskWriteAuthorization.CanDeleteAsync(connection, scope.ProductId, userId, tx: tx)
            : await TaskWriteAuthorization.CanEditAsync(connection, taskId, scope.ProductId, userId, tx: tx);
        if (!allowed)
            throw new TaskConcurrencyException(403, "task_forbidden");
        if (scope.IsDeleted)
            throw new TaskConcurrencyException(409, "task_deleted");
        await ArmExpectedAsync(connection, tx, taskId, expected, scope.Version);
    }

    private static Task<bool> IsActiveUserAsync(DbConnection connection, DbTransaction tx, int userId)
        => connection.ExecuteScalarAsync<bool>(
            "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Users WHERE ID=@userId AND Is_Delete=0 AND Is_Active=1) THEN 1 ELSE 0 END AS bit)",
            new { userId }, tx, commandTimeout: 5);

    public static async Task ArmExpectedAsync(DbConnection connection, DbTransaction tx, int taskId, string? expected, byte[] version)
    {
        if (expected is null)
            throw new TaskConcurrencyException(428, "task_revision_required");
        if (!Regex.IsMatch(expected, @"\A0x[0-9A-Fa-f]{16}\z"))
            throw new TaskConcurrencyException(400, "task_revision_invalid");
        var bytes = Convert.FromHexString(expected[2..]);
        if (!CryptographicOperations.FixedTimeEquals(bytes, version))
            throw new TaskConcurrencyException(409, "task_revision_conflict");
        await AllowWriteAsync(connection, tx, taskId, bytes);
    }

    /// <summary>
    /// Lets this transaction write one task. The caller has locked the task and read this version in the same
    /// transaction, so there is no client revision to compare it with.
    /// </summary>
    internal static Task AllowWriteAsync(DbConnection connection, DbTransaction tx, int taskId, byte[] version)
    {
        // The guards read these transaction-local settings; PostgreSQL drops them at the end of the transaction.
        if (connection.Dialect().Provider == DatabaseProvider.PostgreSql)
            return connection.ExecuteAsync(
                "SELECT set_config('taskrite.task_id',CAST(@taskId AS text),true),set_config('taskrite.task_version',@version,true)",
                new { taskId, version = Convert.ToHexString(version) }, tx, commandTimeout: 5);
        // Transaction-bound session context is consumed by the SQL guards. It cannot authorize a later pooled transaction.
        // SQL Server only: PostgreSQL has no session context.
        return connection.ExecuteAsync(@"
DECLARE @txId bigint=CURRENT_TRANSACTION_ID();
EXEC sys.sp_set_session_context @key=N'TaskCASIdV1',@value=@taskId;
EXEC sys.sp_set_session_context @key=N'TaskCASVersionV1',@value=@Version;
EXEC sys.sp_set_session_context @key=N'TaskCASTransactionV1',@value=@txId;", new { taskId, Version = version }, tx, commandTimeout: 5);
    }

    public static Task<string?> ReadAsync(IConfiguration config, DbConnection connection, int taskId, DbTransaction? tx = null) => Enabled(config)
        ? connection.ExecuteScalarAsync<string?>($"SELECT {connection.Dialect().VersionText("ConcurrencyVersion")} FROM dbo.Tasks WHERE Id=@taskId", new { taskId }, tx, commandTimeout: 5)
        : Task.FromResult<string?>(null);

    public static async Task RollbackAsync(DbTransaction transaction)
    {
        // A killed connection can already have rolled back and zombified its transaction.
        // Cleanup must not replace the original storage/domain failure.
        if (transaction.Connection is null)
            return;
        try
        {
            await transaction.RollbackAsync();
        }
        catch (DbException) { }
        catch (InvalidOperationException) { }
    }

    private sealed record ExpectedTrigger(string ParentTable, string Hash);
    private sealed record TaskScope(int ProductId, byte[] Version, bool IsDeleted);
    private sealed record CheckDefinition(string Name, string Definition, bool Disabled, bool Untrusted, bool Replicated);
    private sealed record TriggerDefinition(string Name, string ParentTable, bool Disabled, bool InsteadOf, bool AnsiNulls, bool QuotedIdentifier, int? ExecuteAs, string? Hash);
}
