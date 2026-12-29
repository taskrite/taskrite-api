using System.Text.Json;
using StackExchange.Redis;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Hubs;

// Pub/sub fan-out of RealtimeEnvelope plus an instance heartbeat used to know whether peers exist.
public sealed class RedisRealtimeBus(RealtimeRedisConnection redis, RealtimeRedisOptions options, RealtimeInstance instance, ILogger<RedisRealtimeBus> logger)
    : BackgroundService, IRealtimeBus
{
    private readonly object _gate = new();
    private readonly List<(string Instance, Func<RealtimeEnvelope, Task> Handler)> _handlers = new();
    private volatile string[] _livePeers = [];
    private int _subscribed;

    public IReadOnlyCollection<string> LiveInstances => _livePeers;
    public bool IsLive(string id) => id == instance.Id || _livePeers.Contains(id);

    public bool HasPeers(string instanceId) => _livePeers.Any(peer => peer != instanceId);

    public async Task PublishAsync(RealtimeEnvelope envelope, CancellationToken cancellationToken)
    {
        var connection = await redis.GetAsync();
        await connection.GetSubscriber().PublishAsync(options.Channel, JsonSerializer.Serialize(envelope));
    }

    public IDisposable Subscribe(string instanceId, Func<RealtimeEnvelope, Task> handler)
    {
        var entry = (instanceId, handler);
        lock (_gate)
            _handlers.Add(entry);
        return new Unsubscriber(() => { lock (_gate) _handlers.Remove(entry); });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(RealtimeRedisOptions.HeartbeatInterval);
        do
        {
            try
            {
                var connection = await redis.GetAsync();
                if (Interlocked.Exchange(ref _subscribed, 1) == 0)
                    (await connection.GetSubscriber().SubscribeAsync(options.Channel)).OnMessage(DispatchAsync);
                await BeatAsync(connection.GetDatabase());
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _livePeers = []; // publishers stop serializing until Redis is back
                logger.LogWarning("Realtime Redis heartbeat failed. FailureType={FailureType}", FailureCode.Of(ex));
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task BeatAsync(IDatabase db)
    {
        await db.StringSetAsync(options.Heartbeat(instance.Id), "1", RealtimeRedisOptions.HeartbeatTtl);
        await db.SetAddAsync(options.Instances, instance.Id);
        var members = (await db.SetMembersAsync(options.Instances)).Select(value => value.ToString()).ToArray();
        var live = new List<string>();
        foreach (var member in members)
            if (member != instance.Id && await db.KeyExistsAsync(options.Heartbeat(member)))
                live.Add(member);
        _livePeers = live.ToArray();
    }

    private async Task DispatchAsync(ChannelMessage message)
    {
        RealtimeEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<RealtimeEnvelope>(message.Message.ToString());
        }
        catch (JsonException)
        {
            logger.LogWarning("Realtime Redis message dropped: malformed envelope.");
            return;
        }

        if (envelope == null || envelope.Origin == instance.Id)
            return;
        (string Instance, Func<RealtimeEnvelope, Task> Handler)[] targets;
        lock (_gate)
            targets = _handlers.Where(h => h.Instance != envelope.Origin).ToArray();
        foreach (var target in targets)
        {
            try
            {
                await target.Handler(envelope);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Realtime intent handling failed. Kind={Kind} FailureType={FailureType}", envelope.Kind, FailureCode.Of(ex));
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        try
        {
            var db = (await redis.GetAsync()).GetDatabase();
            await db.KeyDeleteAsync(options.Heartbeat(instance.Id)); // peers treat us as gone right away
        }
        catch { /* the heartbeat TTL expires anyway */ }
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        private int _disposed;
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) dispose(); }
    }
}
