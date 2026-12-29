using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calendar;

// The invited users of an event. The organizer's own row is never touched here.
// Whoever stays invited keeps their answer, also when the event moves to another time: the client shows the new time
// and everyone can change their answer. Only a new (or newly invited again) participant is asked.
public sealed partial class CalendarRepository
{
    private static async Task SyncParticipantsAsync(DbConnection connection, DbTransaction tx, int eventId, IEnumerable<int> participantUserIds, int userId, CancellationToken cancellationToken)
    {
        var invitedUserIds = participantUserIds
            .Where(id => id > 0 && id != userId)
            .Distinct()
            .ToArray();
        await RequireInviteesInProductAsync(connection, tx, eventId, invitedUserIds, cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.CalendarEventParticipants
            SET IsDeleted = 1,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE CalendarEventId = @EventId
              AND IsOrganizer = 0
              AND IsDeleted = 0
              AND UserId NOT IN @InvitedUserIds",
            new { EventId = eventId, UserId = userId, InvitedUserIds = invitedUserIds },
            transaction: tx,
            cancellationToken: cancellationToken));

        foreach (var participantId in invitedUserIds)
            await InviteAsync(connection, tx, eventId, participantId, userId, cancellationToken);
    }

    private static async Task RequireInviteesInProductAsync(DbConnection connection, DbTransaction tx, int eventId, IReadOnlyCollection<int> invitedUserIds, CancellationToken cancellationToken)
    {
        var productId = await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT ProductId FROM dbo.CalendarEvents WHERE Id=@eventId AND IsDeleted=0", new { eventId }, tx, cancellationToken: cancellationToken));
        foreach (var invitedUserId in invitedUserIds)
            await CalendarMutationAccess.RequireProductAsync(connection, tx, productId, invitedUserId, cancellationToken);
    }

    private static async Task InviteAsync(DbConnection connection, DbTransaction tx, int eventId, int participantId, int userId, CancellationToken cancellationToken)
    {
        var existing = await connection.QuerySingleOrDefaultAsync<ParticipantRow>(new CommandDefinition(@"
                SELECT Id, IsDeleted
                FROM dbo.CalendarEventParticipants
                WHERE CalendarEventId = @EventId
                  AND UserId = @ParticipantId",
            new { EventId = eventId, ParticipantId = participantId },
            transaction: tx,
            cancellationToken: cancellationToken));

        if (existing is { IsDeleted: false })
            return;

        if (existing != null)
        {
            await connection.ExecuteAsync(new CommandDefinition($@"
                    UPDATE dbo.CalendarEventParticipants
                    SET InvitationStatus = 'Pending',
                        RespondedAt = NULL,
                        ResponseNote = NULL,
                        IsDeleted = 0,
                        UpdatedAt = {TurkeySqlTime.Now},
                        UpdatedBy = @UserId
                    WHERE Id = @Id",
                new { existing.Id, UserId = userId },
                transaction: tx,
                cancellationToken: cancellationToken));
            return;
        }

        await connection.ExecuteAsync(new CommandDefinition($@"
                INSERT INTO dbo.CalendarEventParticipants
                (
                    CalendarEventId, UserId, InvitationStatus, IsOrganizer, RespondedAt, ResponseNote,
                    CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted
                )
                VALUES
                (
                    @EventId, @ParticipantId, 'Pending', 0, NULL, NULL,
                    {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, @UserId, @UserId, 0
                )",
            new { EventId = eventId, ParticipantId = participantId, UserId = userId },
            transaction: tx,
            cancellationToken: cancellationToken));
    }

    private sealed record ParticipantRow(int Id, bool IsDeleted);
}
