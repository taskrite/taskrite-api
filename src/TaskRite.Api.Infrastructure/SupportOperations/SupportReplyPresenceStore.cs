using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportOperations;

/// <summary>Who is writing a reply to a ticket right now. Rows expire on their own when a client disappears.</summary>
public sealed class SupportReplyPresenceStore(SupportOperationsDatabase database)
{
    public async Task ClearAsync(int userId, string connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.SupportReplyPresence WHERE ConnectionId=@connection AND UserId=@userId",
            new { connection = connectionId, userId },
            commandTimeout: 2, cancellationToken: cancellationToken));
    }

    /// <summary>
    /// Records whether the user is composing (null only asks) and tells whether someone else is.
    /// Returns null when the user may not read the ticket.
    /// </summary>
    public async Task<bool?> UpdateAsync(int productId, int ticketId, int userId, string connectionId, bool? composing, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        if (!await SupportOperationsAuthorization.CanRead(connection, transaction, productId, ticketId, userId, cancellationToken))
            return null;
        if (composing == true)
        {
            // A client can send twice in parallel.
            if (!await transaction.LockAsync("TaskRite:SupportReplyPresence:" + connectionId, TimeSpan.FromSeconds(5), cancellationToken))
                throw new TimeoutException("Another reply presence update of this connection is still running.");
            var parameters = new { ticketId, userId, connection = connectionId };
            var expiresAt = connection.Dialect().DateAdd("second", "45", "SYSUTCDATETIME()");
            var renewed = await connection.ExecuteAsync(new CommandDefinition(
                $"UPDATE dbo.SupportReplyPresence SET ExpiresAt={expiresAt} WHERE TicketId=@ticketId AND UserId=@userId AND ConnectionId=@connection",
                parameters, transaction, cancellationToken: cancellationToken));
            if (renewed == 0)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    $"INSERT INTO dbo.SupportReplyPresence(TicketId,UserId,ConnectionId,ExpiresAt) VALUES(@ticketId,@userId,@connection,{expiresAt})",
                    parameters, transaction, cancellationToken: cancellationToken));
            }
            await connection.ExecuteAsync(new CommandDefinition("""
                DELETE FROM dbo.SupportReplyPresence WHERE ConnectionId=@connection AND (TicketId<>@ticketId OR UserId<>@userId)
                """, parameters, transaction, cancellationToken: cancellationToken));
        }
        else if (composing == false)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM dbo.SupportReplyPresence WHERE UserId=@userId AND ConnectionId=@connection",
                new { userId, connection = connectionId }, transaction, cancellationToken: cancellationToken));
        }
        var someoneElseIsReplying = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            """
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.SupportReplyPresence present
            JOIN dbo.Support_Tickets st ON st.ID=present.TicketId
            WHERE present.TicketId=@ticketId AND present.ConnectionId<>@connection AND present.ExpiresAt>SYSUTCDATETIME() AND
            """ + " " + SupportOperationsAuthorization.Ticket.Replace("@UserId", "present.UserId") + ") THEN 1 ELSE 0 END AS bit)",
            new { ticketId, connection = connectionId }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return someoneElseIsReplying;
    }
}
