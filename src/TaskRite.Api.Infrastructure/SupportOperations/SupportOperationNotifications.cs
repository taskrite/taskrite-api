using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.SupportOperations;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.SupportOperations;

public static class SupportOperationNotifications
{
    /// <summary>Delivery-time re-check: the user can still read the ticket and still wants (or must get) this event.</summary>
    public static async Task<bool> CanDeliver(DbConnection c, DbTransaction tx, int productId, int ticketId, int user, string kind, int? actor, CancellationToken ct)
    {
        if (user == actor
            || !SupportOperationsPolicy.Events.Contains(kind)
            || !await SupportOperationsAuthorization.CanRead(c, tx, productId, ticketId, user, ct))
            return false;

        return await c.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CAST(CASE WHEN (@kind IN ('SLAWarning','SLABreached','SLAEscalated')
                    AND EXISTS(SELECT 1 FROM dbo.SupportEscalationPolicies WHERE ProductId=@productId AND MandatorySla=1))
                OR NOT EXISTS(SELECT 1 FROM dbo.SupportNotificationPreferences WHERE UserId=@user AND EventType=@kind AND Enabled=0)
                THEN 1 ELSE 0 END AS bit)
            """,
            new { productId, user, kind }, tx, cancellationToken: ct));
    }

    /// <summary>
    /// Adds one outbox message per user who may read the ticket and has not turned the event off.
    /// <paramref name="recipients"/> narrows the audience; it never grants access.
    /// </summary>
    public static async Task Append(DbConnection c, DbTransaction tx, int ticketId, string kind, string operation, int? actor, CancellationToken ct, int[]? recipients = null)
    {
        if (!SupportOperationsPolicy.Events.Contains(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));

        var scope = await c.QuerySingleAsync<TicketScope>(new CommandDefinition("""
            SELECT st.Product_ID ProductId,p.AccountId
            FROM dbo.Support_Tickets st JOIN dbo.Products p ON p.ID=st.Product_ID
            WHERE st.ID=@ticketId AND st.Is_Deleted=0
            """,
            new { ticketId }, tx, cancellationToken: ct));
        var users = await c.QueryAsync<int>(new CommandDefinition("""
            SELECT u.ID FROM dbo.Users u
            WHERE u.ID<>ISNULL(@actor,0) AND u.Is_Delete=0 AND u.Is_Active=1
             AND (@filtered=0 OR u.ID IN @recipients)
             AND ((@kind IN ('SLAWarning','SLABreached','SLAEscalated')
                   AND EXISTS(SELECT 1 FROM dbo.Support_Tickets ps JOIN dbo.SupportEscalationPolicies policy ON policy.ProductId=ps.Product_ID
                              WHERE ps.ID=@ticketId AND policy.MandatorySla=1))
               OR NOT EXISTS(SELECT 1 FROM dbo.SupportNotificationPreferences pref WHERE pref.UserId=u.ID AND pref.EventType=@kind AND pref.Enabled=0))
             AND EXISTS(SELECT 1 FROM dbo.Support_Tickets st WHERE st.ID=@ticketId AND
            """ + " " + SupportOperationsAuthorization.Ticket.Replace("@UserId", "u.ID") + ")",
            new { ticketId, actor, kind, filtered = recipients is null ? 0 : 1, recipients = recipients ?? Array.Empty<int>() },
            tx, commandTimeout: 10, cancellationToken: ct));

        // One message per user keeps the event identity stable per recipient, whatever the size of the audience.
        foreach (var user in users)
        {
            var envelope = new NotificationOutboxScope(scope.AccountId, scope.ProductId, "support-ticket", ticketId, $"{kind}:{operation}:user:{user}");
            await NotificationOutboxStore.AppendAsync(c, tx, envelope, new CreateNotificationMessage
            {
                SupportTicketId = ticketId,
                UserIds = [user],
                Icon = "support-ticket",
                Title = kind,
                Content = "A support ticket update is available.",
                ActionUrl = $"/crm/support-tickets/{ticketId}?productId={scope.ProductId}",
                ActorUserId = actor
            }, ct);
        }
    }

    private sealed record TicketScope(int ProductId, int AccountId);
}
