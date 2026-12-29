using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.DatabaseMigrator;

namespace TaskRite.TestIsolation;

// Static schema fixture inputs only, inside a verified new test catalog. This
// never executes migration governance/history or enables HmacV1/legacy reads.
public static class CurrentRuntimeFixture
{
    public static async Task ExecuteAsync(SqlConnection connection, string path)
    {
        // Fresh signed children already have an unforgeable in-process ownership
        // registration; legacy fixture names must still prove SQL ownership first.
        if (connection.Database.StartsWith("TaskRite_Docker_", StringComparison.Ordinal))
            DockerTestEnvironment.Validate(connection.ConnectionString);
        else
            DockerTestEnvironment.AdmitLegacyTarget(connection.ConnectionString);
        await DockerTestEnvironment.VerifyActualAsync(connection);
        var root = Path.GetFullPath("/work");
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root + "/", StringComparison.Ordinal))
            throw new InvalidOperationException("BLOCKED_SAFETY:FIXTURE_SQL_PATH");
        foreach (var batch in Regex.Split(
            await File.ReadAllTextAsync(full),
            @"(?im)^\s*GO\s*;?\s*$").Where(x => !string.IsNullOrWhiteSpace(x)))
            await connection.ExecuteAsync(batch, commandTimeout: 120);
    }

    public static async Task MailAndCredentialsAsync(SqlConnection connection, bool includeSprintPlanning = true)
    {
        await ExecuteAsync(connection, "/work/database/migrations/0033_private_object_storage.sql");
        await ExecuteAsync(connection, "/work/Tests/TestInfrastructure/CurrentRuntimeFixture.sql");
        foreach (var path in new[] { "0037_microsoft365_support_mail.sql", "0038_microsoft365_shared_mailboxes.sql" })
            await ExecuteCanonicalAsync(connection, path);
        foreach (var path in new[]
        {
            "0039_microsoft365_continuous_security.sql",
            "0040_microsoft365_reliability.sql",
            "0041_support_operations.sql"
        })
            await ExecuteAsync(connection, "/work/database/migrations/" + path);
        await ExecuteCanonicalAsync(connection, "0042_support_inbox_productivity.sql");
        await ExecuteAsync(connection, "/work/database/migrations/0043_product_microsoft_applications.sql");
        if (!await connection.ExecuteScalarAsync<bool>(
            "SELECT CAST(CASE WHEN COL_LENGTH('dbo.Tasks','ConcurrencyVersion') IS NOT NULL THEN 1 ELSE 0 END AS bit)"))
            await ExecuteAsync(connection, "/work/database/migrations/0045_task_cas_contract_v1.sql");
        foreach (var migration in new[]
        {
            "0046_task_cas_transaction_identity.sql",
            "0047_task_cas_statement_fencing.sql",
            "0048_cdn_object_deletion_outbox.sql"
        })
            await ExecuteAsync(connection, "/work/database/migrations/" + migration);
        if (includeSprintPlanning)
            await SprintPlanningAsync(connection);
        await ExecuteAsync(connection, "/work/database/migrations/0050_user_terms_acceptance_request_context.sql");
        await connection.ExecuteAsync("""
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            IF EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.Audit_Logs') AND name=N'CK_Audit_Logs_Source')
            ALTER TABLE dbo.Audit_Logs DROP CONSTRAINT CK_Audit_Logs_Source;
            ALTER TABLE dbo.Audit_Logs
            WITH CHECK ADD CONSTRAINT CK_Audit_Logs_Source CHECK ([Source]=N'Backend' OR [Source]=N'AgentStudioRemote');
            COMMIT
            """);
    }

    // Additive, test-only current contracts. The same signed admission and actual
    // SQL identity checks run before every script; no migration history is fabricated.
    public static async Task NotificationDeliveryAsync(SqlConnection connection)
    {
        await ExecuteAsync(connection, "/work/Tests/TestInfrastructure/RuntimeMessaging.sql");
        await ExecuteAsync(connection, "/work/Tests/TestInfrastructure/NotificationOutbox.sql");
        await ExecuteAsync(connection, "/work/database/migrations/0087_outbox_durable_chat_and_followups.sql");
    }

    public static Task SprintPlanningAsync(SqlConnection connection)
        => ExecuteAsync(connection, "/work/database/migrations/0049_sprint_planning_history.sql");

    public static Task CalendarClaimsAsync(SqlConnection connection)
        => ExecuteAsync(connection, "/work/database/migrations/0032_calendar_reminder_claims_v1.sql");

    private static async Task ExecuteCanonicalAsync(SqlConnection connection, string name, SqlTransaction? transaction = null)
    {
        DockerTestEnvironment.AdmitLegacyTarget(connection.ConnectionString);
        if (transaction is null)
            await DockerTestEnvironment.VerifyActualAsync(connection);
        var migration = MigrationDiscovery.Discover("/work/database/migrations").Single(x => Path.GetFileName(x.Path) == name);
        var plan = MigrationExecution.Resolve(migration);
        foreach (var batch in MigrationRunner.SplitBatches(plan.Sql))
            await connection.ExecuteAsync(batch, transaction: transaction, commandTimeout: 120);
    }

    // The static fixture stops at 0050; the API needs every later migration as well. Execution plans, order
    // and the transaction per file are those of the migrator, but no migration history is written.
    public static async Task RecentMigrationsAsync(SqlConnection connection)
    {
        foreach (var migration in MigrationDiscovery.Discover("/work/database/migrations"))
        {
            if (string.CompareOrdinal(migration.MigrationId, "0051") < 0)
                continue;
            await DockerTestEnvironment.VerifyActualAsync(connection);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
            await ExecuteCanonicalAsync(connection, Path.GetFileName(migration.Path), transaction);
            await transaction.CommitAsync();
        }
    }

    public static Task RemoteControlAsync(SqlConnection connection)
        => ExecuteAsync(connection, "/work/database/migrations/0036_agent_studio_remote_control_plane.sql");
}
