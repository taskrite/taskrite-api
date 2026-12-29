using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calendar;

// Event reads and writes.
public sealed partial class CalendarRepository
{
    public async Task<IReadOnlyCollection<CalendarEventDto>> GetEventsAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default)
    {
        var range = CalendarRange.Of(filter, _timeZone);
        await using var connection = _database.CreateConnection();
        var rows = (await connection.QueryAsync<CalendarEventDto>(new CommandDefinition(@"
            SELECT" + CalendarEventSql.EventColumns + CalendarEventSql.EventSource + @"
            WHERE e.ProductId = @ProductId
              AND e.IsDeleted = 0
              AND (e.AllDay = 1 AND e.StartDateTime < @EndExclusive AND e.EndDateTime >= @StartDate
                   OR e.AllDay = 0 AND e.StartDateTime < @EndAt AND e.EndDateTime >= @StartAt)
              AND " + CalendarEventSql.VisibleToUser + @"
              AND (@Search IS NULL OR e.Title LIKE @Search ESCAPE '~' OR e.Description LIKE @Search ESCAPE '~')
              AND (@EventTypeCount = 0 OR e.EventType IN @EventTypes)
              AND (@PriorityCount = 0 OR ISNULL(e.Priority, '') IN @Priorities)
              AND (@StatusCount = 0 OR ISNULL(e.Status, '') IN @Statuses)
            ORDER BY e.StartDateTime, e.Id",
            new
            {
                ProductId = filter.ProductId,
                UserId = userId,
                StartDate = range.Start,
                range.EndExclusive,
                range.StartAt,
                range.EndAt,
                Search = ContainsPattern(filter.Search),
                EventTypeCount = filter.EventTypes.Count,
                EventTypes = filter.EventTypes,
                PriorityCount = filter.Priorities.Count,
                Priorities = filter.Priorities,
                StatusCount = filter.Statuses.Count,
                Statuses = filter.Statuses
            },
            cancellationToken: cancellationToken))).ToList();

        var readable = await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, filter.ProductId, userId, rows.Where(e => e.RelatedTaskId.HasValue).Select(e => e.RelatedTaskId!.Value), cancellationToken);
        CalendarTaskVisibility.Redact(rows, readable);
        return rows;
    }

    public async Task<CalendarEventDetailDto?> GetEventDetailAsync(int eventId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var item = await connection.QueryFirstOrDefaultAsync<CalendarEventDetailDto>(new CommandDefinition(@"
            SELECT" + CalendarEventSql.EventColumns + @",
                CAST(CASE WHEN e.OwnerUserId = @UserId THEN 1 ELSE 0 END AS bit) AS CanEdit,
                CAST(CASE WHEN e.OwnerUserId = @UserId THEN 1 ELSE 0 END AS bit) AS CanDelete" + CalendarEventSql.EventSource + @"
            WHERE e.Id = @EventId
              AND e.IsDeleted = 0",
            new { EventId = eventId, UserId = userId },
            cancellationToken: cancellationToken));

        if (item == null)
        {
            return null;
        }

        item.Participants = (await connection.QueryAsync<CalendarParticipantDto>(new CommandDefinition(@"
            SELECT
                ep.Id,
                ep.UserId,
                " + CalendarEventSql.PersonName + @" AS DisplayName,
                u.Mail AS Email,
                ep.InvitationStatus,
                ep.IsOrganizer,
                ep.RespondedAt
            FROM dbo.CalendarEventParticipants ep
            INNER JOIN dbo.Users u ON u.ID = ep.UserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE ep.CalendarEventId = @EventId
              AND ep.IsDeleted = 0
            ORDER BY ep.IsOrganizer DESC, DisplayName",
            new { EventId = eventId },
            cancellationToken: cancellationToken))).ToList();

        item.Notes = (await connection.QueryAsync<CalendarEventNoteDto>(new CommandDefinition(@"
            SELECT
                n.Id,
                n.AuthorUserId,
                " + CalendarEventSql.PersonName + @" AS AuthorName,
                n.Note,
                n.CreatedAt,
                n.UpdatedAt
            FROM dbo.CalendarEventNotes n
            INNER JOIN dbo.Users u ON u.ID = n.AuthorUserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE n.CalendarEventId = @EventId
              AND n.IsDeleted = 0
            ORDER BY CASE WHEN n.UpdatedAt IS NULL THEN 1 ELSE 0 END, n.UpdatedAt DESC, n.Id DESC",
            new { EventId = eventId },
            cancellationToken: cancellationToken))).ToList();

        item.Reminders = (await connection.QueryAsync<CalendarReminderDto>(new CommandDefinition(@"
            SELECT Id, ReminderMinutes
            FROM dbo.CalendarEventReminders
            WHERE CalendarEventId = @EventId
              AND IsDeleted = 0
            ORDER BY ReminderMinutes",
            new { EventId = eventId },
            cancellationToken: cancellationToken))).ToList();

        item.MeetingNotesSummary = item.Notes.FirstOrDefault()?.Note;
        var readable = await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, item.ProductId, userId, item.RelatedTaskId is int taskId ? new[] { taskId } : Array.Empty<int>(), cancellationToken);
        CalendarTaskVisibility.Redact(new[] { item }, readable);
        return item;
    }

    public async Task<int> CreateEventAsync(CreateCalendarEventDto request, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginLockingTransactionAsync(cancellationToken);
        await CalendarMutationAccess.RequireProductAsync(connection, tx, request.ProductId, userId, cancellationToken);
        await CalendarMutationAccess.RequireRelationsAsync(connection, tx, request.ProductId, userId, request.DepartmentId, request.RelatedTaskId, cancellationToken);

        var eventId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.CalendarEvents
            (
                ProductId, OwnerUserId, DepartmentId, RelatedTaskId, Title, Description,
                StartDateTime, EndDateTime, AllDay, EventType, Visibility, Location,
                MeetingUrl, ReminderMinutes, Color, Priority, Status, RecurrenceRule,
                CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted
            )
            VALUES
            (
                @ProductId, @OwnerUserId, @DepartmentId, @RelatedTaskId, @Title, @Description,
                @StartDateTime, @EndDateTime, @AllDay, @EventType, @Visibility, @Location,
                @MeetingUrl, @ReminderMinutes, @Color, @Priority, @Status, @RecurrenceRule,
                {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, @UserId, @UserId, 0
            ){connection.Dialect().ReturnIdentity()}",
            new
            {
                request.ProductId,
                OwnerUserId = userId,
                request.DepartmentId,
                request.RelatedTaskId,
                Title = request.Title.Trim(),
                Description = request.Description?.Trim() ?? string.Empty,
                request.StartDateTime,
                request.EndDateTime,
                request.AllDay,
                request.EventType,
                request.Visibility,
                request.Location,
                request.MeetingUrl,
                request.ReminderMinutes,
                request.Color,
                request.Priority,
                request.Status,
                request.RecurrenceRule,
                UserId = userId
            },
            transaction: tx,
            cancellationToken: cancellationToken));

        await SyncParticipantsAsync(connection, tx, eventId, request.ParticipantUserIds, userId, cancellationToken);
        await SyncReminderAsync(connection, tx, eventId, request.ReminderMinutes, userId, cancellationToken);
        await SyncReminderDeliveriesAsync(connection, tx, eventId, userId, cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return eventId;
    }

    public async Task UpdateEventAsync(int eventId, UpdateCalendarEventDto request, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginLockingTransactionAsync(cancellationToken);
        var productId = await CalendarMutationAccess.RequireOwnerAsync(connection, tx, eventId, userId, cancellationToken);
        await CalendarMutationAccess.RequireRelationsAsync(connection, tx, productId, userId, request.DepartmentId, request.RelatedTaskId, cancellationToken);

        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.CalendarEvents
            SET DepartmentId = @DepartmentId,
                RelatedTaskId = @RelatedTaskId,
                Title = @Title,
                Description = @Description,
                StartDateTime = @StartDateTime,
                EndDateTime = @EndDateTime,
                AllDay = @AllDay,
                EventType = @EventType,
                Visibility = @Visibility,
                Location = @Location,
                MeetingUrl = @MeetingUrl,
                ReminderMinutes = @ReminderMinutes,
                Color = @Color,
                Priority = @Priority,
                Status = @Status,
                RecurrenceRule = @RecurrenceRule,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @EventId
              AND OwnerUserId = @UserId
              AND IsDeleted = 0",
            new
            {
                EventId = eventId,
                request.DepartmentId,
                request.RelatedTaskId,
                Title = request.Title.Trim(),
                Description = request.Description?.Trim() ?? string.Empty,
                request.StartDateTime,
                request.EndDateTime,
                request.AllDay,
                request.EventType,
                request.Visibility,
                request.Location,
                request.MeetingUrl,
                request.ReminderMinutes,
                request.Color,
                request.Priority,
                request.Status,
                request.RecurrenceRule,
                UserId = userId
            },
            transaction: tx,
            cancellationToken: cancellationToken));

        if (affected != 1)
            throw new UnauthorizedAccessException("Calendar mutation was not authorized.");
        await SyncParticipantsAsync(connection, tx, eventId, request.ParticipantUserIds, userId, cancellationToken);
        await SyncReminderAsync(connection, tx, eventId, request.ReminderMinutes, userId, cancellationToken);
        await SyncReminderDeliveriesAsync(connection, tx, eventId, userId, cancellationToken);

        await tx.CommitAsync(cancellationToken);
    }

    public async Task DeleteEventAsync(int eventId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using (var tx = await connection.BeginLockingTransactionAsync(cancellationToken))
        {
            var productId = await CalendarMutationAccess.RequireOwnerAsync(connection, tx, eventId, userId, cancellationToken);
            var affected = await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.CalendarEvents SET IsDeleted=1,UpdatedAt={TurkeySqlTime.Now},UpdatedBy=@UserId
                WHERE Id=@EventId AND ProductId=@ProductId AND OwnerUserId=@UserId AND IsDeleted=0",
                new { EventId = eventId, ProductId = productId, UserId = userId }, tx, cancellationToken: cancellationToken));
            if (affected != 1)
                throw new UnauthorizedAccessException("Calendar mutation was not authorized.");
            await tx.CommitAsync(cancellationToken);
        }

        await CancelDeliveriesOfDeletedEventAsync(connection, eventId, userId);
    }

    private async Task CancelDeliveriesOfDeletedEventAsync(DbConnection connection, int eventId, int userId)
    {
        // Only a committed authorized delete may cancel deliveries. The reminder worker also
        // rechecks e.IsDeleted=0 immediately before dispatch; a committed delete is terminal.
        // The caller's token is not used: the delete stands, so its cleanup must not be cut short by a closed request.
        using var cleanupLimit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await using var cleanup = await connection.BeginTransactionAsync(cleanupLimit.Token);
            await CancelReminderDeliveriesAsync(connection, cleanup, eventId, userId, includeProcessing: true, cleanupLimit.Token);
            await cleanup.CommitAsync(cleanupLimit.Token);
        }
        catch (Exception ex) when (ex is DbException or OperationCanceledException)
        {
            // Do not misreport a committed delete as a rolled-back operation. No credential/content logging.
            _logger?.LogError("Calendar reminder cleanup failed after committed delete. EventId={EventId}, FailureType={FailureType}", eventId, FailureCode.Of(ex));
        }
    }
}
