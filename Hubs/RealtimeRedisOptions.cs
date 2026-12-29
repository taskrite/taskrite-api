using StackExchange.Redis;

namespace TaskRite.Api.Hubs;

// Realtime:Backplane=Redis.
// Redis is never a system of record: losing it resets presence and drops cross-instance events,
// while local delivery and every authorization check keep working.
public sealed class RealtimeRedisOptions
{
    public string ConnectionString { get; init; } = "";
    public string Prefix { get; init; } = "taskrite:";
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan HeartbeatTtl = TimeSpan.FromSeconds(30);

    public static RealtimeRedisOptions Read(IConfiguration configuration)
    {
        var connection = configuration["Realtime:Redis:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Realtime:Redis:ConnectionString is required when Realtime:Backplane is Redis.");
        var environment = configuration["Realtime:Redis:Environment"] ?? configuration["ASPNETCORE_ENVIRONMENT"] ?? "default";
        return new RealtimeRedisOptions { ConnectionString = connection, Prefix = $"taskrite:{environment.ToLowerInvariant()}:rt:" };
    }

    public RedisChannel Channel => RedisChannel.Literal(Prefix + "publish:v1");
    public RedisKey Heartbeat(string instance) => Prefix + "inst:" + instance;
    public RedisKey Instances => Prefix + "instances";
    public RedisKey InstanceUsers(string instance) => Prefix + "inst-users:" + instance;
    public RedisKey UserInstances(int userId) => Prefix + "user:" + userId;
}
