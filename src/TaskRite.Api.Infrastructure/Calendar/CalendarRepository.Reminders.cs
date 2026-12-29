using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calendar;

// Reminder scheduling and delivery rows.
public sealed partial class CalendarRepository
{
    private static async Task SyncReminderAsync(DbConnection connection, DbTransaction tx, int eventId, int? reminderMinutes, int userId, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.CalendarEventReminders
            SET IsDeleted = 1,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE CalendarEventId = @EventId",
            new { EventId = eventId, UserId = userId },
            transaction: tx,
            cancellationToken: cancellationToken));

        if (!reminderMinutes.HasValue || reminderMinutes.Value < 0)
        {
            return;
        }

        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.CalendarEventReminders
            (
                CalendarEventId, ReminderMinutes, LastTriggeredAt, CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted
            )
            VALUES
            (
                @EventId, @ReminderMinutes, NULL, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, @UserId, @UserId, 0
            )",
            new { EventId = eventId, ReminderMinutes = reminderMinutes.Value, UserId = userId },
            transaction: tx,
            cancellationToken: cancellationToken));
    }

    private async Task SyncReminderDeliveriesAsync(DbConnection connection, DbTransaction tx, int eventId, int userId, CancellationToken cancellationToken)
    {
        await CancelReminderDeliveriesAsync(connection, tx, eventId, userId, includeProcessing: false, cancellationToken);

        // Deliveries are planned in UTC. An all-day event starts at midnight in the installation's time zone.
        var reminderTime = connection.Dialect().DateAdd("minute", "-e.ReminderMinutes", "e.StartDateTime");
        const string startedTime = "e.StartDateTime";
        foreach (var sql in new[]
        {
            RetireMovedDeliverySql("'Reminder'", reminderTime),
            RetireMovedDeliverySql("'Started'", startedTime),
            ScheduleDeliverySql("'Reminder'", "e.ReminderMinutes", reminderTime, "AND ISNULL(e.ReminderMinutes, 0) > 0"),
            ScheduleDeliverySql("'Started'", "0", startedTime, extraCondition: "")
        })
        {
            await connection.ExecuteAsync(new CommandDefinition(sql,
                new { EventId = eventId, UserId = userId, TimeZone = InstallationSqlTime.Name(_database.Dialect, _timeZone) },
                transaction: tx,
                cancellationToken: cancellationToken));
        }
    }

    private static string DeliveryAtUtc(string storedTime) => $"""
        CASE WHEN e.AllDay = 1 THEN CAST({storedTime} AT TIME ZONE @TimeZone AT TIME ZONE 'UTC' AS datetime2)
             ELSE CAST(SWITCHOFFSET(TODATETIMEOFFSET({storedTime}, '+03:00'), '+00:00') AS datetime2) END
        """;

    /// <summary>
    /// Makes room for a new delivery when the event or its reminder moved: a delivery that was sent, failed or is being
    /// sent for the old time no longer counts. One whose time did not change stays, so nobody is reminded twice.
    /// </summary>
    private static string RetireMovedDeliverySql(string deliveryType, string localTime) => $@"
            UPDATE dbo.CalendarEventReminderDeliveries
            SET IsDeleted = 1,
                UpdatedAtUtc = SYSUTCDATETIME(),
                UpdatedBy = @UserId
            WHERE CalendarEventId = @EventId
              AND DeliveryType = {deliveryType}
              AND IsDeleted = 0
              AND ReminderAtUtc <> (SELECT {DeliveryAtUtc(localTime)} FROM dbo.CalendarEvents e WHERE e.Id = @EventId);";

    /// <summary>Plans one kind of delivery for the owner and every participant who does not have one yet.</summary>
    private static string ScheduleDeliverySql(string deliveryType, string reminderMinutes, string localTime, string extraCondition) => $@"
            INSERT INTO dbo.CalendarEventReminderDeliveries
            (
                CalendarEventId, UserId, DeliveryType, ReminderMinutes, ReminderAtUtc, Status,
                RetryCount, CreatedAtUtc, UpdatedAtUtc, CreatedBy, UpdatedBy, IsDeleted
            )
            SELECT
                e.Id,
                recipients.UserId,
                {deliveryType},
                {reminderMinutes},
                {DeliveryAtUtc(localTime)},
                'Pending',
                0,
                SYSUTCDATETIME(),
                SYSUTCDATETIME(),
                @UserId,
                @UserId,
                0
            FROM dbo.CalendarEvents e
            INNER JOIN
            (
                SELECT Id AS EventId, OwnerUserId AS UserId
                FROM dbo.CalendarEvents
                WHERE Id = @EventId
                UNION
                SELECT CalendarEventId, UserId
                FROM dbo.CalendarEventParticipants
                WHERE CalendarEventId = @EventId
                  AND IsDeleted = 0
            ) recipients ON recipients.EventId = e.Id
            WHERE e.Id = @EventId
              AND e.IsDeleted = 0
              AND ISNULL(e.Status, 'Planned') NOT IN ('Cancelled', 'Done')
              {extraCondition}
              AND {DeliveryAtUtc(localTime)} > SYSUTCDATETIME()
              AND NOT EXISTS
              (
                  SELECT 1
                  FROM dbo.CalendarEventReminderDeliveries existing
                  WHERE existing.CalendarEventId = e.Id
                    AND existing.UserId = recipients.UserId
                    AND existing.DeliveryType = {deliveryType}
                    AND existing.IsDeleted = 0
              );";

    private static async Task CancelReminderDeliveriesAsync(DbConnection connection, DbTransaction tx, int eventId, int userId, bool includeProcessing, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.CalendarEventReminderDeliveries
            SET Status = 'Cancelled',
                IsDeleted = 1,
                UpdatedAtUtc = SYSUTCDATETIME(),
                UpdatedBy = @UserId
            WHERE CalendarEventId = @EventId
              AND IsDeleted = 0
              AND (Status = 'Pending' OR (@IncludeProcessing = 1 AND Status = 'Processing'));",
            new { EventId = eventId, UserId = userId, IncludeProcessing = includeProcessing },
            transaction: tx,
            cancellationToken: cancellationToken));
    }
}
