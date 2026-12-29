using TaskRite.Api.Application.Calendar.Models;
namespace TaskRite.Api.Application.Calendar;

public sealed class CalendarReminderClaimLostException : InvalidOperationException { }
public sealed class CalendarReminderRecipientRevokedException : InvalidOperationException { }

public interface ICalendarReminderRepository
{
    Task<IReadOnlyCollection<CalendarReminderDeliveryDto>> ClaimDueDeliveriesAsync(DateTime nowUtc, int batchSize, CancellationToken cancellationToken = default);
    Task<CalendarReminderDeliveryDto?> GetAuthorizedRecipientAsync(long deliveryId, CancellationToken cancellationToken = default);
    Task<bool> RenewAndAuthorizeAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default);
    Task MarkSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default);
    Task MarkNotificationSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default);
    Task MarkEmailStartedAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default);
    Task MarkEmailSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default);
    Task MarkFailedAsync(long deliveryId, Guid claimId, string error, int maxRetryCount, CancellationToken cancellationToken = default);
}
