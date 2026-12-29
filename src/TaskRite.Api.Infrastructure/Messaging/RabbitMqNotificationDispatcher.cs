using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class RabbitMqNotificationDispatcher : INotificationDispatcher
{
    private readonly IMessagePublisher _publisher;
    private readonly ILogger<RabbitMqNotificationDispatcher> _logger;

    public RabbitMqNotificationDispatcher(IMessagePublisher publisher, ILogger<RabbitMqNotificationDispatcher> logger)
    {
        _publisher = publisher;
        _logger = logger;
    }

    public async Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
    {
        try
        {
            await _publisher.PublishAsync(MessagingMessageTypes.NotificationCreate, message, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Notification message publish failed. MessageId={MessageId} MessageType={MessageType} Provider={Provider}", FailureCode.Of(ex), message.MessageId, MessagingMessageTypes.NotificationCreate, "RabbitMQ");
            throw;
        }
    }
}


