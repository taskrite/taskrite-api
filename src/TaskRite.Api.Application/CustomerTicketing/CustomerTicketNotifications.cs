using System.Globalization;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>
/// In-app notifications for the operations side of customer ticketing.
/// Delivery is best effort: a notification failure never blocks the ticket mutation that triggered it.
/// </summary>
internal static class CustomerTicketNotifications
{
    // The product scope is required: the web client resolves notification links against an explicit workspace.
    // Links carry the opaque reference code, never the sequential database id (numeric only for un-migrated databases).
    public static string DeskUrl(int productId, int ticketId, string? reference)
    {
        var key = CustomerTicketReference.TryExtractCode(reference) ?? ticketId.ToString(CultureInfo.InvariantCulture);
        return $"/crm/customer-ticket-reporting?workspace={productId}&ticket={key}";
    }

    public static async Task TryNotifyAsync(
        INotificationDispatcher dispatcher,
        int productId,
        IReadOnlyCollection<int> userIds,
        string title,
        string content,
        int ticketId,
        CancellationToken cancellationToken,
        string? reference = null)
    {
        try
        {
            await dispatcher.DispatchAsync(new CreateNotificationMessage
            {
                // Targeted when an owner exists; otherwise the product's members are notified.
                UserIds = userIds,
                ProductId = userIds.Count == 0 ? productId : 0,
                Title = Truncate(title, 200),
                Content = Truncate(content, 2000),
                Category = "notification",
                Icon = "support",
                ActionUrl = DeskUrl(productId, ticketId, reference)
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Best effort by design.
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..(max - 3)] + "...";
}
