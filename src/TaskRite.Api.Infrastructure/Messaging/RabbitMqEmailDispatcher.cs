using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class RabbitMqEmailDispatcher : IEmailDispatcher
{
    private readonly IMessagePublisher _publisher;
    private readonly ILogger<RabbitMqEmailDispatcher> _logger;

    public RabbitMqEmailDispatcher(IMessagePublisher publisher, ILogger<RabbitMqEmailDispatcher> logger)
    {
        _publisher = publisher;
        _logger = logger;
    }

    public async Task DispatchAsync(SendEmailMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = EmailDeliveryBudget.Remaining(message, DateTime.UtcNow);
        try
        {
            await _publisher.PublishAsync(MessagingMessageTypes.EmailSend, message, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError("Email message publish failed. MessageId={MessageId} MessageType={MessageType} FailureType={FailureType} Provider={Provider}", message.MessageId, MessagingMessageTypes.EmailSend, FailureCode.Of(ex), "RabbitMQ");
            throw;
        }
    }
}


