using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Options;

namespace TaskRite.Api.Infrastructure.Messaging;

public abstract class RabbitMqConsumerBackgroundService<TMessage> : BackgroundService, IConsumerReadiness
{
    private const string ProviderName = "RabbitMQ";
    private const string RetryCountHeader = "x-retry-count";
    private const string DeliveryOutcomeHeader = "x-delivery-outcome";

    private readonly RabbitMqConnection _connection;
    private readonly MessagingOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ProcessedMessageStore _processedMessages;
    private readonly ILogger _logger;
    private IModel? _channel;
    private AsyncEventingBasicConsumer? _consumer;

    public string WorkerName => GetType().Name;
    public bool IsConsumerActive => _channel is { IsOpen: true } && _consumer is { IsRunning: true } && ExecuteTask is { IsCompleted: false };

    protected RabbitMqConsumerBackgroundService(
        RabbitMqConnection connection,
        IOptions<MessagingOptions> options,
        IServiceScopeFactory scopeFactory,
        ProcessedMessageStore processedMessages,
        ILogger logger)
    {
        _connection = connection;
        _options = options.Value;
        _scopeFactory = scopeFactory;
        _processedMessages = processedMessages;
        _logger = logger;
    }

    protected abstract string QueueName { get; }
    protected abstract string MessageType { get; }
    protected virtual bool PersistProcessing(TMessage message) => true;
    protected abstract Guid GetMessageId(TMessage message);
    protected abstract Task HandleMessageAsync(TMessage message, IServiceProvider services, CancellationToken cancellationToken);
    protected virtual Task HandleAttemptAsync(TMessage message, int retryCount, IServiceProvider services, CancellationToken cancellationToken)
        => HandleMessageAsync(message, services, cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            for (var failures = 0; ; failures++)
            {
                if (await ConsumeUntilClosedAsync(stoppingToken))
                    failures = 0;
                await Task.Delay(ResubscribeDelay(failures), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The channel stays open until Dispose, so that running handlers can still answer for their message.
            CancelConsumer();
        }
    }

    /// <summary>Returns whether the subscription was reached before it ended.</summary>
    private async Task<bool> ConsumeUntilClosedAsync(CancellationToken stoppingToken)
    {
        var subscribed = false;
        try
        {
            var closed = Subscribe(stoppingToken);
            subscribed = true;
            await closed.WaitAsync(stoppingToken);
            _logger.LogWarning("RabbitMQ subscription ended; subscribing again. MessageType={MessageType} QueueName={QueueName}", MessageType, QueueName);
        }
        catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            _logger.LogWarning("RabbitMQ subscription failed; trying again. FailureType={FailureType} MessageType={MessageType} QueueName={QueueName}", FailureCode.Of(error), MessageType, QueueName);
        }

        CloseChannel();
        return subscribed;
    }

    /// <summary>Starts the consumer. The returned task completes when its channel closes or the broker cancels it.</summary>
    private Task Subscribe(CancellationToken stoppingToken)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = _connection.GetConnection().CreateModel();
        _channel = channel;
        channel.ModelShutdown += (_, _) => closed.TrySetResult();
        RabbitMqMessagePublisher.EnsureQueues(channel, QueueName);
        channel.BasicQos(0, _options.RabbitMQ.PrefetchCount, false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        _consumer = consumer;
        consumer.Received += (_, args) => OnReceivedAsync(channel, args, stoppingToken);
        consumer.ConsumerCancelled += (_, _) =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        channel.BasicConsume(QueueName, autoAck: false, consumer);

        _logger.LogInformation(
            "RabbitMQ consumer started. MessageType={MessageType} QueueName={QueueName} Provider={Provider} CustomerInstance={CustomerInstance}",
            MessageType, QueueName, ProviderName, _options.InstancePrefix);
        return closed.Task;
    }

    private TimeSpan ResubscribeDelay(int failures)
    {
        var longest = TimeSpan.FromSeconds(Math.Max(1, _options.RabbitMQ.NetworkRecoveryIntervalSeconds));
        var backoff = MessageRetryPolicy.Backoff(failures);
        return backoff < longest ? backoff : longest;
    }

    private void CancelConsumer()
    {
        try
        {
            if (_channel is { IsOpen: true } channel && _consumer is { IsRunning: true } consumer)
                foreach (var tag in consumer.ConsumerTags)
                    channel.BasicCancel(tag);
        }
        catch (RabbitMQ.Client.Exceptions.OperationInterruptedException) { /* Transport may close during host shutdown. */ }
    }

    private void CloseChannel()
    {
        try
        {
            _channel?.Dispose();
        }
        catch
        {
            // Broker requeues unacked deliveries on channel loss.
        }
    }

    private async Task OnReceivedAsync(IModel channel, BasicDeliverEventArgs args, CancellationToken stoppingToken)
    {
        TMessage? message = default;
        Guid messageId = Guid.Empty;
        var retryCount = GetRetryCount(args.BasicProperties);
        var handled = false;

        try
        {
            message = JsonSerializer.Deserialize<TMessage>(Encoding.UTF8.GetString(args.Body.ToArray()), MessagingJson.Options)
                ?? throw new JsonException($"Unable to deserialize {typeof(TMessage).Name}.");
            messageId = GetMessageId(message);

            _logger.LogInformation(
                "RabbitMQ message received. MessageId={MessageId} MessageType={MessageType} QueueName={QueueName} RetryCount={RetryCount} Provider={Provider} CustomerInstance={CustomerInstance}",
                messageId, MessageType, QueueName, retryCount, ProviderName, _options.InstancePrefix);

            if (PersistProcessing(message) && await _processedMessages.HasProcessedAsync(messageId, MessageType, stoppingToken))
            {
                _logger.LogInformation(
                    "Duplicate RabbitMQ message skipped. MessageId={MessageId} MessageType={MessageType} QueueName={QueueName} Provider={Provider} CustomerInstance={CustomerInstance}",
                    messageId, MessageType, QueueName, ProviderName, _options.InstancePrefix);
                channel.BasicAck(args.DeliveryTag, false);
                return;
            }

            using var scope = _scopeFactory.CreateScope();
            await HandleAttemptAsync(message, retryCount, scope.ServiceProvider, stoppingToken);
            handled = true;

            if (PersistProcessing(message) && !await _processedMessages.TryMarkProcessedAsync(messageId, MessageType, stoppingToken))
            {
                _logger.LogInformation(
                    "Duplicate RabbitMQ message marked by another worker. MessageId={MessageId} MessageType={MessageType} QueueName={QueueName} Provider={Provider} CustomerInstance={CustomerInstance}",
                    messageId, MessageType, QueueName, ProviderName, _options.InstancePrefix);
            }

            channel.BasicAck(args.DeliveryTag, false);
            _logger.LogInformation(
                "RabbitMQ message processed. MessageId={MessageId} MessageType={MessageType} QueueName={QueueName} Provider={Provider} CustomerInstance={CustomerInstance}",
                messageId, MessageType, QueueName, ProviderName, _options.InstancePrefix);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            ReturnToQueue(channel, args.DeliveryTag);
        }
        catch (Exception ex)
        {
            // The email may already have left, so a failure after sending must not look like a safe retry.
            var failure = handled && message is SendEmailMessage ? new MessageDeliveryException(DeliveryOutcome.Unknown) : ex;
            await HandleFailureAsync(channel, args, message, messageId, retryCount, failure, stoppingToken);
        }
    }

    private async Task HandleFailureAsync(IModel channel, BasicDeliverEventArgs args, TMessage? message, Guid messageId, int retryCount, Exception exception, CancellationToken cancellationToken)
    {
        _logger.LogWarning("RabbitMQ processing failed; attempting confirmed handoff. FailureType={FailureType} MessageType={MessageType} RetryCount={RetryCount}", FailureCode.Of(exception), MessageType, retryCount);
        DeliveryOutcome? emailOutcome = message is SendEmailMessage
            ? (exception as MessageDeliveryException)?.Outcome ?? DeliveryOutcome.Unknown
            : null;
        if (emailOutcome.HasValue)
            _logger.LogWarning("Email delivery handoff. Outcome={Outcome}", emailOutcome.Value);

        try
        {
            var delay = MessageRetryPolicy.Delay(message, exception, retryCount, _options.RabbitMQ.MaxRetryCount, DateTime.UtcNow);
            var targetQueue = delay.HasValue ? QueueName : MessagingQueueNames.DeadLetterOf(QueueName);
            var nextRetryCount = delay.HasValue ? retryCount + 1 : retryCount;
            if (delay.HasValue)
                await Task.Delay(delay.Value, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // Never mix consumer delivery tags with publisher confirmation state.
            using (var publisher = _connection.GetConnection().CreateModel())
            {
                Republish(publisher, targetQueue, args.BasicProperties, args.Body.ToArray(), nextRetryCount,
                    TimeSpan.FromSeconds(_options.RabbitMQ.PublisherConfirmTimeoutSeconds), emailOutcome?.ToString());
            }
            channel.BasicAck(args.DeliveryTag, false);
        }
        catch (Exception failure)
        {
            _logger.LogWarning("RabbitMQ handoff uncertain; original not acknowledged. FailureType={FailureType} MessageType={MessageType}", FailureCode.Of(failure), MessageType);
            ReturnToQueue(channel, args.DeliveryTag);
        }
    }

    private static void ReturnToQueue(IModel channel, ulong deliveryTag)
    {
        try
        {
            if (channel.IsOpen)
                channel.BasicNack(deliveryTag, false, requeue: true);
        }
        catch
        {
            try
            {
                channel.Close();
            }
            catch
            {
                // Broker requeues unacked deliveries on channel loss.
            }
        }
    }

    private static void Republish(IModel channel, string queueName, IBasicProperties sourceProperties, byte[] body, int retryCount, TimeSpan confirmTimeout, string? deliveryOutcome = null)
    {
        var returned = 0;
        EventHandler<BasicReturnEventArgs> onReturn = (_, _) => Interlocked.Exchange(ref returned, 1);
        channel.ConfirmSelect();
        channel.BasicReturn += onReturn;
        try
        {
            var properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = sourceProperties.ContentType ?? "application/json";
            properties.Type = sourceProperties.Type;
            properties.MessageId = sourceProperties.MessageId;
            properties.CorrelationId = sourceProperties.CorrelationId;
            properties.Headers = sourceProperties.Headers == null
                ? new Dictionary<string, object>() : new Dictionary<string, object>(sourceProperties.Headers);
            properties.Headers[RetryCountHeader] = retryCount;
            if (deliveryOutcome != null)
                properties.Headers[DeliveryOutcomeHeader] = deliveryOutcome;
            channel.BasicPublish(string.Empty, queueName, mandatory: true, properties, body);
            if (!channel.WaitForConfirms(confirmTimeout) || Volatile.Read(ref returned) != 0)
                throw new IOException("RabbitMQ handoff was not confirmed and routed.");
        }
        finally { channel.BasicReturn -= onReturn; }
    }

    private static int GetRetryCount(IBasicProperties properties)
    {
        if (properties.Headers != null && properties.Headers.TryGetValue(RetryCountHeader, out var value))
        {
            return value switch
            {
                int number => number,
                long number => (int)number,
                byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
                _ => 0
            };
        }

        return 0;
    }

    public override void Dispose()
    {
        CloseChannel();
        base.Dispose();
    }
}
