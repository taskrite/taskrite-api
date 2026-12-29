using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Hubs;

// Leader-only: an instance that crashed never sent UserOffline for its users. Once its heartbeat
// expires, announce those users offline unless another live instance still has them.
public sealed class RedisPresenceSweeper(RealtimeRedisConnection redis, RealtimeRedisOptions options, RedisRealtimeBus bus,
    ChatPresenceRegistry registry, ChatPresenceBroadcaster broadcaster, ILogger<RedisPresenceSweeper> logger, IWorkerLeadership? leadership = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (await leadership.IsLeaderOrSoleAsync(nameof(RedisPresenceSweeper), stoppingToken))
                    await SweepAsync();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("Presence sweep failed. FailureType={FailureType}", FailureCode.Of(ex)); }
        }
    }

    internal async Task SweepAsync()
    {
        var db = (await redis.GetAsync()).GetDatabase();
        foreach (var member in await db.SetMembersAsync(options.Instances))
        {
            var dead = member.ToString();
            if (bus.IsLive(dead) || await db.KeyExistsAsync(options.Heartbeat(dead)))
                continue;
            var changes = new List<PresenceChange>();
            foreach (var entry in await db.HashGetAllAsync(options.InstanceUsers(dead)))
            {
                if (!int.TryParse(entry.Name.ToString(), out var userId))
                    continue;
                await db.SetRemoveAsync(options.UserInstances(userId), dead);
                var remaining = await db.SetMembersAsync(options.UserInstances(userId));
                if (remaining.Any(peer => bus.IsLive(peer.ToString())))
                    continue;
                changes.Add(new PresenceChange(userId, entry.Value.ToString(), false, registry.NextRevision(), DateTimeOffset.UtcNow, "Offline"));
            }
            if (changes.Count > 0)
                await broadcaster.PublishAsync(changes);
            await db.KeyDeleteAsync(options.InstanceUsers(dead));
            await db.SetRemoveAsync(options.Instances, dead);
        }
    }
}
