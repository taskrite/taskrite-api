using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Calendar;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class DirectNotificationDispatcher : INotificationDispatcher
{
    private readonly INotificationDeliveryService _notificationDelivery;
    private readonly ILogger<DirectNotificationDispatcher> _logger;
    private readonly ICalendarReminderRepository? _reminders;

    public DirectNotificationDispatcher(INotificationDeliveryService notificationDelivery, ILogger<DirectNotificationDispatcher> logger, ICalendarReminderRepository? reminders = null)
    {
        _notificationDelivery = notificationDelivery;
        _logger = logger;
        _reminders = reminders;
    }

    public async Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
    {
        if (!await CalendarReminderDispatchGuard.AllowedAsync(message, _reminders, cancellationToken))
            throw new CalendarReminderRecipientRevokedException();
        _logger.LogInformation("Direct provider used for notification. MessageId={MessageId} MessageType={MessageType} Provider={Provider}", message.MessageId, MessagingMessageTypes.NotificationCreate, "Direct");
        await _notificationDelivery.SendNotificationAsync(message, cancellationToken);
    }
}
