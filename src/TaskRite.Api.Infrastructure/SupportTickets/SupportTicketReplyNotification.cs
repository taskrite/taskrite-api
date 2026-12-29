using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>
/// Requester notification for a public reply on an interactive support ticket, captured in the reply transaction
/// through the transactional notification outbox (event type <c>support-ticket-reply</c>).
/// </summary>
public static class SupportTicketReplyNotification
{
    public const string EventType = "support-ticket-reply";
    public const string Icon = "ticket-reply";
    public const string Title = "New reply to your support ticket";
    public const string Content = "A reply is available in your support ticket.";

    public static string ActionUrl(int productId, int ticketId) => $"/crm/support-tickets/{ticketId}?productId={productId}";

    /// <summary>
    /// Appends the outbox intent for the ticket requester. Returns false when the outbox is disabled so the caller
    /// keeps the legacy post-commit dispatch; returns true when the intent was captured or nobody needs notifying.
    /// </summary>
    public static async Task<bool> CaptureAsync(IConfiguration configuration, DbConnection connection, DbTransaction transaction,
        int productId, int ticketId, int responseId, int actorUserId, CancellationToken ct)
    {
        if (!NotificationOutboxStore.Enabled(configuration))
            return false;

        var scope = await connection.QuerySingleOrDefaultAsync<TicketScope>(new CommandDefinition(@"
            SELECT st.Created_By AS OwnerId, p.AccountId
            FROM dbo.Support_Tickets_Interactive st
            JOIN dbo.Products p ON p.ID = st.Product_ID
            WHERE st.ID = @ticketId AND st.Product_ID = @productId AND st.Is_Deleted = 0",
            new { ticketId, productId }, transaction, commandTimeout: 5, cancellationToken: ct));
        if (scope is null || scope.AccountId is not > 0)
            throw new NotificationOutboxUnavailableException();
        if (scope.OwnerId is not > 0 || scope.OwnerId == actorUserId)
            return true;
        var owner = scope.OwnerId.Value;
        if (!await RecipientMayReceiveAsync(connection, transaction, productId, ticketId, owner, actorUserId, ct))
            return true;

        await NotificationOutboxStore.AppendAsync(connection, transaction,
            new NotificationOutboxScope(scope.AccountId.Value, productId, EventType, ticketId, $"response:{responseId}:user:{owner}"),
            new CreateNotificationMessage
            {
                UserIds = [owner],
                Icon = Icon,
                Category = "notification",
                Title = Title,
                Content = Content,
                ActionUrl = ActionUrl(productId, ticketId),
                ActorUserId = actorUserId
            }, ct);
        return true;
    }

    /// <summary>Same audience as the legacy dispatch: the requester (never the replier) with current product and ticket read access.</summary>
    public static async Task<bool> RecipientMayReceiveAsync(DbConnection connection, DbTransaction? transaction,
        int productId, int ticketId, int userId, int? actorUserId, CancellationToken ct)
    {
        if (userId <= 0 || userId == actorUserId)
            return false;
        var isRequester = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Support_Tickets_Interactive
                WHERE ID = @ticketId AND Product_ID = @productId AND Is_Deleted = 0 AND Created_By = @userId) THEN 1 ELSE 0 END AS bit)",
            new { ticketId, productId, userId }, transaction, commandTimeout: 5, cancellationToken: ct));
        return isRequester && await InteractiveTicketAuthorization.CanReadAsync(connection, transaction, productId, ticketId, userId, ct);
    }

    private sealed record TicketScope(int? OwnerId, int? AccountId);
}
