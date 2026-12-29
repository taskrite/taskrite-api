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

public sealed class NotificationMessageConsumer : RabbitMqConsumerBackgroundService<CreateNotificationMessage>
{
    public NotificationMessageConsumer(
        RabbitMqConnection connection,
        MessagingQueueNames queueNames,
        IOptions<MessagingOptions> options,
        IServiceScopeFactory scopeFactory,
        ProcessedMessageStore processedMessages,
        ILogger<NotificationMessageConsumer> logger)
        : base(connection, options, scopeFactory, processedMessages, logger)
    {
        QueueName = queueNames.NotificationCreate;
    }

    protected override string QueueName { get; }
    protected override string MessageType => MessagingMessageTypes.NotificationCreate;
    protected override Guid GetMessageId(CreateNotificationMessage message) => message.MessageId;

    protected override async Task HandleMessageAsync(CreateNotificationMessage message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message.CalendarReminderDeliveryId.HasValue && !await CalendarReminderDispatchGuard.AllowedAsync(message, services.GetRequiredService<ICalendarReminderRepository>(), cancellationToken))
            return; // Permanent authorization loss: acknowledge, never retry delivery.
        var notificationDelivery = services.GetRequiredService<INotificationDeliveryService>();
        await notificationDelivery.SendNotificationAsync(message, cancellationToken);
    }
}






