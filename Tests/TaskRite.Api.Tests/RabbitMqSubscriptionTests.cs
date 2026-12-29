using System.Reflection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using TaskRite.Api.Application.Messaging.Options;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>How a consumer lives through a broker that is down, comes back or drops it. No broker is used.</summary>
public sealed class RabbitMqSubscriptionTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    private readonly Broker _broker = new();

    [Fact]
    public async Task Broker_that_is_down_at_startup_is_tried_again_until_it_answers()
    {
        _broker.IsDown = true;
        using var connection = Connection();
        using var worker = new Worker(connection);

        await worker.StartAsync(CancellationToken.None);
        await Until(() => _broker.Attempts >= 2);

        Assert.False(worker.ExecuteTask!.IsCompleted);
        Assert.False(worker.IsConsumerActive);
        var whileDown = await CheckAsync(connection, worker);
        Assert.Equal((HealthStatus.Unhealthy, "RabbitMQ connection is closed."), (whileDown.Status, whileDown.Description));

        _broker.IsDown = false;
        await Until(() => worker.IsConsumerActive);
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync(connection, worker)).Status);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Closed_channel_is_reported_and_replaced()
    {
        using var connection = Connection();
        using var worker = new Worker(connection);
        await worker.StartAsync(CancellationToken.None);
        await Until(() => worker.IsConsumerActive);

        _broker.Channels[0].Close();

        var afterLoss = await CheckAsync(connection, worker);
        Assert.Equal((HealthStatus.Unhealthy, "RabbitMQ consumers are not subscribed: Worker."), (afterLoss.Status, afterLoss.Description));
        await Until(() => worker.IsConsumerActive);
        Assert.Equal(2, _broker.Channels.Count);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Consumer_that_the_broker_cancelled_subscribes_again()
    {
        using var connection = Connection();
        using var worker = new Worker(connection);
        await worker.StartAsync(CancellationToken.None);
        await Until(() => worker.IsConsumerActive);

        await _broker.Channels[0].Consumer!.HandleBasicCancel(Channel.ConsumerTag);

        await Until(() => _broker.Channels.Count == 2 && worker.IsConsumerActive);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Message_is_answered_on_the_channel_that_delivered_it()
    {
        using var connection = Connection();
        using var worker = new Worker(connection) { Handling = new TaskCompletionSource() };
        await worker.StartAsync(CancellationToken.None);
        await Until(() => worker.IsConsumerActive);
        var delivery = _broker.Channels[0].DeliverAsync("{}");
        _broker.Channels[0].Close();
        await Until(() => _broker.Channels.Count == 2 && worker.IsConsumerActive);

        worker.Handling.SetResult();
        await delivery;

        Assert.Equal(1, _broker.Channels[0].Acks);
        Assert.Equal(0, _broker.Channels[1].Acks);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stopping_the_host_ends_the_wait_for_the_broker()
    {
        _broker.IsDown = true;
        using var connection = Connection();
        using var worker = new Worker(connection);
        await worker.StartAsync(CancellationToken.None);
        await Until(() => _broker.Attempts >= 1);

        await worker.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Stopping_the_host_cancels_the_consumer_and_does_not_subscribe_again()
    {
        using var connection = Connection();
        using var worker = new Worker(connection);
        await worker.StartAsync(CancellationToken.None);
        await Until(() => worker.IsConsumerActive);

        await worker.StopAsync(CancellationToken.None).WaitAsync(Patience);

        Assert.False(worker.IsConsumerActive);
        Assert.Equal([Channel.ConsumerTag], Assert.Single(_broker.Channels).Cancelled);
    }

    private static readonly IOptions<MessagingOptions> Settings =
        Options.Create(new MessagingOptions { RabbitMQ = new RabbitMqOptions { NetworkRecoveryIntervalSeconds = 1 } });

    private RabbitMqConnection Connection() => new(Settings, NullLogger<RabbitMqConnection>.Instance, _ => _broker.Connect());

    private static Task<HealthCheckResult> CheckAsync(RabbitMqConnection connection, Worker worker)
        => new RabbitMqHealthCheck(connection, [worker]).CheckHealthAsync(new HealthCheckContext());

    private static async Task Until(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(Patience);
        while (!condition())
            await Task.Delay(20, deadline.Token);
    }

    private sealed class Worker(RabbitMqConnection connection)
        : RabbitMqConsumerBackgroundService<object>(connection, Settings, new Scopes(), null!, NullLogger.Instance)
    {
        public TaskCompletionSource? Handling { get; init; }
        protected override string QueueName => "synthetic";
        protected override string MessageType => "synthetic";
        protected override bool PersistProcessing(object message) => false;
        protected override Guid GetMessageId(object message) => Guid.Empty;
        protected override Task HandleMessageAsync(object message, IServiceProvider services, CancellationToken cancellationToken) => Handling!.Task;
    }

    private sealed class Scopes : Microsoft.Extensions.DependencyInjection.IServiceScopeFactory, Microsoft.Extensions.DependencyInjection.IServiceScope
    {
        public IServiceProvider ServiceProvider => null!;
        public Microsoft.Extensions.DependencyInjection.IServiceScope CreateScope() => this;
        public void Dispose() { }
    }

    private sealed class Broker
    {
        private int _attempts;
        public volatile bool IsDown;
        public int Attempts => _attempts;
        public List<Channel> Channels { get; } = [];

        public IConnection Connect()
        {
            Interlocked.Increment(ref _attempts);
            if (IsDown)
                throw new IOException("Synthetic broker outage");
            var connection = DispatchProxy.Create<IConnection, OpenConnection>();
            ((OpenConnection)(object)connection).Broker = this;
            return connection;
        }

        public IModel OpenChannel()
        {
            var channel = DispatchProxy.Create<IModel, Channel>();
            Channels.Add((Channel)(object)channel);
            return channel;
        }
    }

    public class OpenConnection : DispatchProxy
    {
        internal object Broker = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_IsOpen" => true,
            "CreateModel" => ((Broker)Broker).OpenChannel(),
            _ => null
        };
    }

    public class Channel : DispatchProxy
    {
        public const string ConsumerTag = "synthetic-tag";
        private EventHandler<ShutdownEventArgs>? _shutdown;
        private volatile bool _closed;

        public AsyncEventingBasicConsumer? Consumer { get; private set; }
        public int Acks { get; private set; }
        public List<string> Cancelled { get; } = [];

        public void Close()
        {
            _closed = true;
            _shutdown?.Invoke(this, new ShutdownEventArgs(ShutdownInitiator.Peer, 320, "Synthetic loss"));
        }

        public Task DeliverAsync(string body)
            => Consumer!.HandleBasicDeliver(
                ConsumerTag,
                1,
                false,
                "",
                "synthetic",
                DispatchProxy.Create<IBasicProperties, RecoveryCacheAndMessagingSecurityTests.Properties>(),
                System.Text.Encoding.UTF8.GetBytes(body));

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_IsOpen":
                    return !_closed;
                case "add_ModelShutdown":
                    _shutdown += (EventHandler<ShutdownEventArgs>)args![0]!;
                    break;
                case "QueueDeclare":
                    return new QueueDeclareOk("synthetic", 0, 0);
                case "BasicConsume":
                    Consumer = args!.OfType<AsyncEventingBasicConsumer>().Single();
                    Consumer.HandleBasicConsumeOk(ConsumerTag).GetAwaiter().GetResult();
                    return ConsumerTag;
                case "BasicCancel":
                    Cancelled.Add((string)args![0]!);
                    Consumer!.HandleBasicCancelOk(ConsumerTag).GetAwaiter().GetResult();
                    break;
                case "BasicAck":
                    Acks++;
                    break;
                case "Dispose":
                    _closed = true;
                    break;
            }

            return null;
        }
    }
}
