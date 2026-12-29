using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Messaging.Options;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class RabbitMqMessagePublisher : IMessagePublisher
{
    private readonly RabbitMqConnection _connection;
    private readonly MessagingQueueNames _queueNames;
    private readonly MessagingOptions _options;
    private readonly ILogger<RabbitMqMessagePublisher> _logger;
    private readonly object _publishLock = new();
    private IModel? _channel;

    public RabbitMqMessagePublisher(RabbitMqConnection connection, MessagingQueueNames queueNames, IOptions<MessagingOptions> options, ILogger<RabbitMqMessagePublisher> logger)
    {
        _connection = connection;
        _queueNames = queueNames;
        _options = options.Value;
        _logger = logger;
    }

    public Task PublishAsync<T>(string messageType, T message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var queueName = _queueNames.GetQueueName(messageType);
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, MessagingJson.Options));

        lock (_publishLock)
        {
            var channel = GetChannel();
            EnsureQueues(channel, queueName);

            var properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = "application/json";
            properties.Type = messageType;
            properties.MessageId = TryGetMessageId(message)?.ToString();
            properties.Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            channel.BasicPublish(exchange: string.Empty, routingKey: queueName, mandatory: true, basicProperties: properties, body: body);
            if (!channel.WaitForConfirms(TimeSpan.FromSeconds(_options.RabbitMQ.PublisherConfirmTimeoutSeconds)))
            {
                _logger.LogError("RabbitMQ publish confirm timed out. MessageId={MessageId} MessageType={MessageType} QueueName={QueueName} Provider={Provider} CustomerInstance={CustomerInstance}", properties.MessageId, messageType, queueName, "RabbitMQ", _options.InstancePrefix);
                throw new TimeoutException($"RabbitMQ publish confirm timed out for queue '{queueName}'.");
            }

            _logger.LogInformation("RabbitMQ message published. MessageId={MessageId} MessageType={MessageType} QueueName={QueueName} Provider={Provider} CustomerInstance={CustomerInstance}", properties.MessageId, messageType, queueName, "RabbitMQ", _options.InstancePrefix);
        }

        return Task.CompletedTask;
    }

    private IModel GetChannel()
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        _channel?.Dispose();
        _channel = _connection.GetConnection().CreateModel();
        _channel.ConfirmSelect();
        return _channel;
    }

    internal static void EnsureQueues(IModel channel, string queueName)
    {
        channel.QueueDeclare(queue: MessagingQueueNames.DeadLetterOf(queueName), durable: true, exclusive: false, autoDelete: false);
        channel.QueueDeclare(queue: queueName, durable: true, exclusive: false, autoDelete: false);
    }

    private static Guid? TryGetMessageId<T>(T message)
    {
        var property = typeof(T).GetProperty("MessageId");
        return property?.GetValue(message) is Guid messageId ? messageId : null;
    }
}
