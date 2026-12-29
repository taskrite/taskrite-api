using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>Best-effort notifications to ticket followers. A follower who lost read access is skipped.</summary>
public sealed class SupportTicketFollowerNotifier : ISupportTicketFollowerNotifier
{
    public static readonly string NotifyRecipientsSql = @"
SELECT f.User_ID
FROM dbo.Support_Ticket_Followers f
JOIN dbo.Support_Tickets_Interactive st ON st.ID = f.Ticket_ID AND st.Product_ID = f.Product_ID
WHERE f.Ticket_ID = @TicketId AND f.Product_ID = @ProductId AND f.User_ID <> @ActorId
  AND (st.Created_By IS NULL OR f.User_ID <> st.Created_By)
  AND " + SupportTicketInsightRepository.FollowerVisible + @"
ORDER BY f.Created_At, f.User_ID OFFSET 0 ROWS FETCH NEXT @Max ROWS ONLY";

    private readonly TaskRiteDatabase _database;
    private readonly INotificationDispatcher? _notifications;
    private readonly ILogger<SupportTicketFollowerNotifier>? _logger;

    public SupportTicketFollowerNotifier(
        IConfiguration configuration,
        INotificationDispatcher? notifications = null,
        ILogger<SupportTicketFollowerNotifier>? logger = null)
    {
        _database = TaskRiteDatabase.From(configuration);
        _notifications = notifications;
        _logger = logger;
    }

    public async Task NotifyAsync(int productId, int ticketId, int actorUserId, string title, string content, CancellationToken cancellationToken = default)
    {
        if (_notifications == null || productId <= 0 || ticketId <= 0)
            return;
        try
        {
            await using var connection = _database.CreateConnection();
            var recipients = (await connection.QueryAsync<int>(new CommandDefinition(NotifyRecipientsSql,
                new { ProductId = productId, TicketId = ticketId, ActorId = actorUserId, Max = SupportTicketInsightRepository.MaxFollowers }, cancellationToken: cancellationToken))).ToArray();
            if (recipients.Length == 0)
                return;
            await _notifications.DispatchAsync(new CreateNotificationMessage
            {
                ProductId = 0,
                UserIds = recipients,
                Icon = "ticket",
                Category = "support",
                Title = title,
                Content = content,
                ActionUrl = $"/crm/support-tickets/{ticketId}?productId={productId}"
            }, cancellationToken);
        }
        catch (DbException ex) when (ex.IsMissingObject())
        {
            // Followers are not deployed yet.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("FailureType={FailureType} Ticket follower notification failed for ticket {TicketId}.", FailureCode.Of(ex), ticketId);
        }
    }
}
