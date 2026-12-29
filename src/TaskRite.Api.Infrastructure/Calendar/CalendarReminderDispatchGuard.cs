using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Infrastructure.Calendar;

// Checked at the actual Direct dispatch / RabbitMQ consumer boundary, not only at enqueue.
// Messages that do not come from a calendar reminder are always allowed.
public static class CalendarReminderDispatchGuard
{
    public static async Task<bool> AllowedAsync(SendEmailMessage message, ICalendarReminderRepository? repository, CancellationToken ct)
    {
        if (message.CalendarReminderDeliveryId is not long deliveryId)
            return true;
        var recipient = await FindRecipientAsync(deliveryId, repository, ct);
        return recipient is not null && !string.IsNullOrWhiteSpace(recipient.RecipientEmail)
            && string.Equals(recipient.RecipientEmail, message.To, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<bool> AllowedAsync(CreateNotificationMessage message, ICalendarReminderRepository? repository, CancellationToken ct)
    {
        if (message.CalendarReminderDeliveryId is not long deliveryId)
            return true;
        var recipient = await FindRecipientAsync(deliveryId, repository, ct);
        return recipient is not null && message.ProductId == 0 && message.UserIds.Count == 1 && message.UserIds.Single() == recipient.UserId;
    }

    private static Task<CalendarReminderDeliveryDto?> FindRecipientAsync(long deliveryId, ICalendarReminderRepository? repository, CancellationToken ct)
        => repository is null
            ? throw new InvalidOperationException("Calendar recipient authorization is required.")
            : repository.GetAuthorizedRecipientAsync(deliveryId, ct);
}
