using Dapper;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calendar;

// Invitations, agenda, task overlay and notes.
public sealed partial class CalendarRepository
{
    public async Task<IReadOnlyCollection<CalendarInvitationDto>> GetInvitationsAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var items = (await connection.QueryAsync<CalendarInvitationDto>(new CommandDefinition(@"
            SELECT
                e.Id AS EventId,
                ep.Id AS ParticipantId,
                ep.InvitationStatus,
                e.Title,
                e.Description,
                e.StartDateTime,
                e.EndDateTime,
                e.AllDay,
                e.EventType,
                e.Visibility,
                " + CalendarEventSql.PersonName + @" AS SenderName,
                e.Location,
                e.MeetingUrl,
                t.Id AS RelatedTaskId,
                t.Title AS RelatedTaskTitle,
                e.Priority
            FROM dbo.CalendarEventParticipants ep
            INNER JOIN dbo.CalendarEvents e ON e.Id = ep.CalendarEventId AND e.IsDeleted = 0
            INNER JOIN dbo.Users u ON u.ID = e.OwnerUserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN dbo.Tasks t ON t.Id = e.RelatedTaskId AND t.ProductId = e.ProductId AND t.IsDeleted = 0
            WHERE ep.UserId = @UserId
              AND ep.IsDeleted = 0
              AND e.ProductId = @ProductId
            ORDER BY
                CASE ep.InvitationStatus
                    WHEN 'Pending' THEN 0
                    WHEN 'Tentative' THEN 1
                    WHEN 'Accepted' THEN 2
                    WHEN 'Declined' THEN 3
                    ELSE 4
                END,
                e.StartDateTime",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken))).ToList();

        var readable = await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, productId, userId, items.Where(e => e.RelatedTaskId.HasValue).Select(e => e.RelatedTaskId!.Value), cancellationToken);
        CalendarTaskVisibility.Redact(items, readable);
        return items;
    }

    public async Task UpdateInvitationStatusAsync(int eventId, int userId, UpdateInvitationStatusDto request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginLockingTransactionAsync(cancellationToken);
        await CalendarMutationAccess.RequireParticipantAsync(connection, tx, eventId, userId, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.CalendarEventParticipants
            SET InvitationStatus = @Status,
                ResponseNote = @ResponseNote,
                RespondedAt = {TurkeySqlTime.Now},
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE CalendarEventId = @EventId
              AND UserId = @UserId
              AND IsDeleted = 0",
            new
            {
                EventId = eventId,
                UserId = userId,
                Status = request.Status,
                request.ResponseNote
            },
            transaction: tx, cancellationToken: cancellationToken));
        if (affected != 1)
            throw new UnauthorizedAccessException("Calendar mutation was not authorized.");
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<CalendarAgendaItemDto>> GetAgendaAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default)
    {
        var events = await GetEventsAsync(filter, userId, cancellationToken);
        var tasks = await GetTasksAsync(filter, userId, cancellationToken);

        return events
            .Select(item => new CalendarAgendaItemDto
            {
                Source = "event",
                Id = item.Id,
                RelatedTaskId = item.RelatedTaskId,
                Title = item.Title,
                Description = item.Description,
                StartDateTime = item.StartDateTime,
                EndDateTime = item.EndDateTime,
                AllDay = item.AllDay,
                Type = item.EventType,
                Priority = item.Priority,
                Status = item.Status,
                Color = item.Color,
                IsTaskBacked = item.IsTaskBacked
            })
            .Concat(tasks
                .Where(task => task.DueDate.HasValue)
                .Select(task => new CalendarAgendaItemDto
                {
                    Source = "task",
                    Id = task.Id,
                    RelatedTaskId = task.Id,
                    Title = task.Title,
                    Description = task.Description,
                    StartDateTime = task.DueDate!.Value,
                    EndDateTime = task.DueDate,
                    AllDay = true,
                    Type = "Task",
                    Priority = task.Priority,
                    Status = task.Status,
                    Color = null,
                    IsTaskBacked = true
                }))
            .OrderBy(item => item.StartDateTime)
            .ThenBy(item => item.Title)
            .ToList();
    }

    public async Task<IReadOnlyCollection<CalendarTaskItemDto>> GetTasksAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default)
    {
        var range = CalendarRange.Of(filter, _timeZone);
        await using var connection = _database.CreateConnection();
        var rows = (await connection.QueryAsync<CalendarTaskItemDto>(new CommandDefinition(@"
            SELECT
                t.Id,
                t.ProductId,
                t.Title,
                t.Description,
                t.DueDate,
                t.Priority,
                ISNULL(pc.Status, 'todo') AS Status,
                pc.ColumnLabel,
                p.User_ID AS AssigneeId,
                CASE
                    WHEN NULLIF(" + CalendarEventSql.ProfileFullName + @", '') IS NOT NULL
                        THEN " + CalendarEventSql.ProfileFullName + @"
                    ELSE t.Assignee
                END AS AssigneeName
            FROM dbo.Tasks t
            LEFT JOIN dbo.ProductColumns pc ON pc.Id = t.ProductColumnId AND pc.ProductId = t.ProductId AND (pc.IsDeleted = 0 OR pc.IsDeleted IS NULL)
            LEFT JOIN dbo.Principals p ON p.ID = t.AssigneePrincipalId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = p.User_ID
            WHERE t.ProductId = @ProductId
              AND t.IsDeleted = 0
              AND t.DueDate IS NOT NULL
              AND t.DueDate >= @StartDate
              AND t.DueDate < @EndExclusive
              AND (@Search IS NULL OR t.Title LIKE @Search ESCAPE '~' OR t.Description LIKE @Search ESCAPE '~')
              AND (@PriorityCount = 0 OR ISNULL(t.Priority, '') IN @Priorities)
              AND (@StatusCount = 0 OR ISNULL(pc.Status, '') IN @Statuses)
              AND (
                    @IncludeAssignedTasks = 0
                    OR p.User_ID = @UserId
                    OR t.AssigneeId = @UserId
              )
            ORDER BY t.DueDate, t.Id",
            new
            {
                ProductId = filter.ProductId,
                UserId = userId,
                StartDate = range.Start,
                range.EndExclusive,
                Search = ContainsPattern(filter.Search),
                PriorityCount = filter.Priorities.Count,
                Priorities = filter.Priorities,
                StatusCount = filter.Statuses.Count,
                Statuses = filter.Statuses,
                filter.IncludeAssignedTasks
            },
            cancellationToken: cancellationToken))).ToList();

        var readable = await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, filter.ProductId, userId, rows.Select(t => t.Id), cancellationToken);
        return rows.Where(t => readable.Contains(t.Id)).ToList();
    }

    public async Task<int> AddNoteAsync(int eventId, int userId, string note, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginLockingTransactionAsync(cancellationToken);
        await CalendarMutationAccess.RequireViewerAsync(connection, tx, eventId, userId, cancellationToken);
        var result = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.CalendarEventNotes
            (
                CalendarEventId, AuthorUserId, Note, CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted
            )
            VALUES
            (
                @EventId, @UserId, @Note, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, @UserId, @UserId, 0
            ){connection.Dialect().ReturnIdentity()}",
            new { EventId = eventId, UserId = userId, Note = note },
            transaction: tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
        return result;
    }

    public async Task UpdateNoteAsync(int eventId, int noteId, int userId, string note, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginLockingTransactionAsync(cancellationToken);
        await CalendarMutationAccess.RequireViewerAsync(connection, tx, eventId, userId, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.CalendarEventNotes
            SET Note = @Note,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @NoteId
              AND CalendarEventId = @EventId
              AND AuthorUserId = @UserId
              AND IsDeleted = 0",
            new { EventId = eventId, NoteId = noteId, UserId = userId, Note = note },
            transaction: tx, cancellationToken: cancellationToken));
        if (affected != 1)
            throw new UnauthorizedAccessException("Calendar mutation was not authorized.");
        await tx.CommitAsync(cancellationToken);
    }
}
