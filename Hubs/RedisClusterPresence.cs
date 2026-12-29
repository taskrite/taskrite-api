using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Hubs;

// user:{id} = set of instances where the user has a chat connection; inst-users:{instance} = hash
// userId → username, used to announce users of an instance that died without disconnecting.
public sealed class RedisClusterPresence(RealtimeRedisConnection redis, RealtimeRedisOptions options, RealtimeInstance instance,
    RedisRealtimeBus bus, ILogger<RedisClusterPresence> logger) : IClusterPresence
{
    public async Task MarkAsync(PresenceChange change, CancellationToken cancellationToken = default)
    {
        var db = (await redis.GetAsync()).GetDatabase();
        if (change.IsOnline)
        {
            await db.SetAddAsync(options.UserInstances(change.UserId), instance.Id);
            await db.HashSetAsync(options.InstanceUsers(instance.Id), change.UserId, change.Username);
        }
        else
        {
            await db.SetRemoveAsync(options.UserInstances(change.UserId), instance.Id);
            await db.HashDeleteAsync(options.InstanceUsers(instance.Id), change.UserId);
        }
    }

    public async Task<IReadOnlySet<int>> OnlineElsewhereAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default)
    {
        var result = new HashSet<int>();
        if (userIds.Count == 0 || bus.LiveInstances.Count == 0)
            return result;
        var db = (await redis.GetAsync()).GetDatabase();
        var batch = db.CreateBatch();
        var lookups = userIds.Distinct().Select(id => (Id: id, Members: batch.SetMembersAsync(options.UserInstances(id)))).ToArray();
        batch.Execute();
        foreach (var lookup in lookups)
            if ((await lookup.Members).Any(member => member.ToString() is var peer && peer != instance.Id && bus.IsLive(peer)))
                result.Add(lookup.Id);
        return result;
    }

    public async Task PublishPreferenceAsync(int userId, string username, string preference, long version, CancellationToken cancellationToken = default)
    {
        if (!bus.HasPeers(instance.Id))
            return;
        try
        {
            await bus.PublishAsync(new RealtimeEnvelope(RealtimeEnvelope.CurrentVersion, instance.Id, RealtimeEnvelopeKinds.PresencePreference,
                UserId: userId, Username: username, Preference: preference, PreferenceVersion: version), cancellationToken);
        }
        catch (Exception ex) { logger.LogWarning("Presence preference publish failed. FailureType={FailureType}", FailureCode.Of(ex)); }
    }
}
