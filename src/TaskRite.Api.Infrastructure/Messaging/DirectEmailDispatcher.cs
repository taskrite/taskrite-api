using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Calendar;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class DirectEmailDispatcher : IEmailDispatcher
{
    private readonly IEmailDeliveryService _emailService;
    private readonly ILogger<DirectEmailDispatcher> _logger;
    private readonly ICalendarReminderRepository? _reminders;
    private readonly IEmailDeliveryTracker? _delivery;

    public DirectEmailDispatcher(IEmailDeliveryService emailService, ILogger<DirectEmailDispatcher> logger, IEmailDeliveryTracker? delivery = null, ICalendarReminderRepository? reminders = null)
    {
        _emailService = emailService;
        _logger = logger;
        _reminders = reminders;
        _delivery = delivery;
    }

    public async Task DispatchAsync(SendEmailMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = EmailDeliveryBudget.Remaining(message, DateTime.UtcNow);
        if (!await CalendarReminderDispatchGuard.AllowedAsync(message, _reminders, cancellationToken))
            throw new CalendarReminderRecipientRevokedException();
        _logger.LogInformation("Direct provider used for email. MessageId={MessageId} MessageType={MessageType} Provider={Provider}", message.MessageId, MessagingMessageTypes.EmailSend, "Direct");
        if (_delivery != null && !message.SuppressPersistence)
            await _delivery.DeliverAsync(message, () => _emailService.SendEmailAsync(message, cancellationToken), cancellationToken);
        else if (message.DeliveryAttemptId != null)
            throw new InvalidOperationException("Tracked email store required.");
        else
            await _emailService.SendEmailAsync(message, cancellationToken);
    }
}
