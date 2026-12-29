using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Messaging.Options;
using TaskRite.Api.Infrastructure.Calendar;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class EmailMessageConsumer : RabbitMqConsumerBackgroundService<SendEmailMessage>
{
    private readonly ProcessedMessageStore _attempts;

    public EmailMessageConsumer(
        RabbitMqConnection connection,
        MessagingQueueNames queueNames,
        IOptions<MessagingOptions> options,
        IServiceScopeFactory scopeFactory,
        ProcessedMessageStore processedMessages,
        ILogger<EmailMessageConsumer> logger)
        : base(connection, options, scopeFactory, processedMessages, logger)
    {
        _attempts = processedMessages;
        QueueName = queueNames.EmailSend;
    }

    protected override string QueueName { get; }
    protected override string MessageType => MessagingMessageTypes.EmailSend;
    protected override bool PersistProcessing(SendEmailMessage message) => !message.SuppressPersistence;
    protected override Guid GetMessageId(SendEmailMessage message) => message.MessageId;

    protected override Task HandleMessageAsync(SendEmailMessage message, IServiceProvider services, CancellationToken cancellationToken)
        => HandleAttemptAsync(message, 0, services, cancellationToken);

    protected override async Task HandleAttemptAsync(SendEmailMessage message, int retryCount, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message.CalendarReminderDeliveryId.HasValue && !await CalendarReminderDispatchGuard.AllowedAsync(message, services.GetRequiredService<ICalendarReminderRepository>(), cancellationToken))
            return; // Permanent authorization loss: acknowledge, never retry delivery.
        cancellationToken.ThrowIfCancellationRequested();
        _ = EmailDeliveryBudget.Remaining(message, DateTime.UtcNow);
        var emailService = services.GetRequiredService<IEmailDeliveryService>();
        async Task Send()
        {
            if (!message.SuppressPersistence && message.DeliveryAttemptId != null)
                await services.GetRequiredService<IEmailDeliveryTracker>().DeliverAsync(message, () => emailService.SendEmailAsync(message, cancellationToken), cancellationToken);
            else
                await emailService.SendEmailAsync(message, cancellationToken);
        }
        // SuppressPersistence remains available for non-sensitive messages; no new storage is forced on it.
        if (message.SuppressPersistence)
            await Send();
        else
            await EmailDeliveryExecution.FencedAsync(
            () => _attempts.TryBeginEmailAttemptAsync(message.MessageId, retryCount, cancellationToken),
            () => _attempts.ConfirmEmailRejectionAsync(message.MessageId, retryCount, CancellationToken.None), Send);
    }
}






