using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Finds the due-date reminders to send today and records which ones were sent.</summary>
internal static class TaskDueDateReminderStore
{
    // The range lock makes simultaneous claims wait for each other; without it SQL Server may end one as a deadlock victim.
    internal static string ClaimSql(SqlDialect dialect) => $@"
            INSERT INTO dbo.TaskDueDateReminderLog (TaskId, ProductId, ReminderType, ReminderDate)
            SELECT @TaskId, @ProductId, @ReminderType, CAST(@ReminderDate AS date)
            WHERE NOT EXISTS (
                SELECT 1
                FROM dbo.TaskDueDateReminderLog{dialect.Hint("UPDLOCK,HOLDLOCK")}
                WHERE TaskId = @TaskId
                  AND ReminderType = @ReminderType
                  AND ReminderDate = CAST(@ReminderDate AS date)
            )";

    internal static async Task EnsureLogAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection.Dialect().Provider == DatabaseProvider.PostgreSql)
            return;
        // SQL Server only: the PostgreSQL migration creates the table.
        await connection.ExecuteAsync(new CommandDefinition($@"
            IF OBJECT_ID('dbo.TaskDueDateReminderLog', 'U') IS NULL
            BEGIN
                CREATE TABLE dbo.TaskDueDateReminderLog
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    TaskId INT NOT NULL,
                    ProductId INT NOT NULL,
                    ReminderType NVARCHAR(32) NOT NULL,
                    ReminderDate DATE NOT NULL,
                    SentAt DATETIME NOT NULL DEFAULT ({TurkeySqlTime.Now})
                );
            END;

            IF NOT EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE name = 'UX_TaskDueDateReminderLog_Task_Type_Date'
                  AND object_id = OBJECT_ID('dbo.TaskDueDateReminderLog')
            )
            BEGIN
                CREATE UNIQUE INDEX UX_TaskDueDateReminderLog_Task_Type_Date
                    ON dbo.TaskDueDateReminderLog(TaskId, ReminderType, ReminderDate);
            END;",
            cancellationToken: cancellationToken));
    }

    /// <summary>Open tasks due today or tomorrow whose reminder was not sent yet today.</summary>
    internal static async Task<List<Reminder>> FindDueAsync(DbConnection connection, InstallationTimeZone zone, CancellationToken cancellationToken)
    {
        var today = await connection.ExecuteScalarAsync<DateTime>(new CommandDefinition(
            "SELECT " + InstallationSqlTime.Today(connection.Dialect(), zone), cancellationToken: cancellationToken));
        const string reminderType = @"CASE
                    WHEN CAST(t.DueDate AS date) = @tomorrow THEN 'due_tomorrow'
                    WHEN CAST(t.DueDate AS date) = @today THEN 'due_today'
                    ELSE ''
                END";
        return (await connection.QueryAsync<Reminder>(new CommandDefinition($@"
            SELECT
                t.Id AS TaskId,
                t.ProductId,
                t.Title,
                t.DueDate,
                p.Name AS ProductName,
                {reminderType} AS ReminderType,
                CAST(@today AS date) AS ReminderDate
            FROM dbo.Tasks t
            INNER JOIN dbo.Products p ON p.ID = t.ProductId AND p.Deleted_At IS NULL
            LEFT JOIN dbo.ProductColumns pc ON pc.Id = t.ProductColumnId AND pc.IsDeleted = 0
            WHERE t.IsDeleted = 0
              AND t.DueDate IS NOT NULL
              AND CAST(t.DueDate AS date) IN (@today, @tomorrow)
              AND LOWER(COALESCE(NULLIF(pc.Status, ''), NULLIF(pc.ColumnName, ''), NULLIF(pc.ColumnLabel, ''), '')) NOT IN ('done', 'completed', 'tamamlandi', 'tamamlandı')
              AND NOT EXISTS (
                  SELECT 1
                  FROM dbo.TaskDueDateReminderLog l
                  WHERE l.TaskId = t.Id
                    AND l.ReminderType = {reminderType}
                    AND l.ReminderDate = CAST(@today AS date)
              )",
            new { today, tomorrow = today.AddDays(1) },
            cancellationToken: cancellationToken))).ToList();
    }

    /// <summary>The assignee, the creator and every member of the product.</summary>
    internal static async Task<IReadOnlyCollection<int>> GetRecipientUserIdsAsync(DbConnection connection, int taskId, int productId, CancellationToken cancellationToken)
    {
        var hasLegacyAssignment = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN COL_LENGTH(N'dbo.Tasks', N'AssignedToUserId') IS NULL THEN 0 ELSE 1 END AS bit)",
            cancellationToken: cancellationToken));
        var legacyAssignment = hasLegacyAssignment
            ? @"UNION ALL SELECT t.AssignedToUserId AS UserId
                FROM dbo.Tasks t
                WHERE t.Id = @TaskId AND t.ProductId = @ProductId AND t.IsDeleted = 0
                  AND t.AssignedToUserId IS NOT NULL"
            : string.Empty;
        var sql = @"
            WITH TaskScope AS (
                SELECT Id, ProductId, CreatedBy, AssigneePrincipalId
                FROM dbo.Tasks
                WHERE Id = @TaskId AND ProductId = @ProductId AND IsDeleted = 0
            )
            SELECT DISTINCT UserId
            FROM (
                SELECT p.User_ID AS UserId
                FROM TaskScope t
                INNER JOIN dbo.Principals p ON p.ID = t.AssigneePrincipalId
                WHERE p.Principal_Type = 'USER' AND p.Is_Active = 1 AND p.User_ID IS NOT NULL
                UNION ALL
                SELECT CreatedBy AS UserId FROM TaskScope WHERE CreatedBy IS NOT NULL
                UNION ALL
                SELECT User_ID AS UserId FROM dbo.Product_Users
                WHERE Product_ID = @ProductId AND (IS_DELETED = 0 OR IS_DELETED IS NULL)
                  AND EXISTS (SELECT 1 FROM TaskScope)
                " + legacyAssignment + @"
            ) recipients
            WHERE UserId > 0";
        return (await connection.QueryAsync<int>(new CommandDefinition(sql,
            new { TaskId = taskId, ProductId = productId },
            cancellationToken: cancellationToken))).ToArray();
    }

    /// <summary>
    /// True only for the caller whose insert created the log row; a concurrent duplicate either
    /// sees the row (0 rows) or loses on UX_TaskDueDateReminderLog_Task_Type_Date.
    /// </summary>
    internal static async Task<bool> TryClaimAsync(DbConnection connection, Reminder reminder, CancellationToken cancellationToken)
    {
        try
        {
            return await connection.ExecuteAsync(new CommandDefinition(ClaimSql(connection.Dialect()), reminder, cancellationToken: cancellationToken)) == 1;
        }
        catch (DbException ex) when (ex.IsUniqueViolation())
        {
            return false;
        }
    }

    internal static async Task ReleaseClaimAsync(DbConnection connection, Reminder reminder, CancellationToken cancellationToken)
    {
        try
        {
            await connection.ExecuteAsync(new CommandDefinition($@"
                DELETE FROM dbo.TaskDueDateReminderLog
                WHERE TaskId = @TaskId
                  AND ReminderType = @ReminderType
                  AND ReminderDate = CAST(@ReminderDate AS date)",
                reminder,
                cancellationToken: cancellationToken));
        }
        catch
        {
            // Best effort: a stuck claim only skips today's reminder, it never duplicates it.
        }
    }

    internal sealed class Reminder
    {
        public int TaskId { get; init; }
        public int ProductId { get; init; }
        public string Title { get; init; } = string.Empty;
        public DateTime? DueDate { get; init; }
        public string ProductName { get; init; } = string.Empty;
        public string ReminderType { get; init; } = string.Empty;
        /// <summary>The day the reminder is sent on, in the installation's time zone.</summary>
        public DateTime ReminderDate { get; init; }
    }
}
