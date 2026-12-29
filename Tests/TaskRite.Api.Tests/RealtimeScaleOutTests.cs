using System.Reflection;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Realtime;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RealtimeScaleOutTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Hybrid_revisions_follow_the_clock_and_stay_monotonic()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero));
        var registry = new ChatPresenceRegistry(clock);
        var first = registry.Join(1, "a", "c1", 5)!;
        Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds() * 1000, first.Revision);
        var second = registry.Join(2, "b", "c2", 5)!; // same millisecond: counter breaks the tie
        Assert.Equal(first.Revision + 1, second.Revision);
        clock.SetUtcNow(clock.GetUtcNow().AddSeconds(-5)); // clock stepped back: never goes backwards
        Assert.True(registry.NextRevision() > second.Revision);
        clock.SetUtcNow(clock.GetUtcNow().AddSeconds(10));
        Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds() * 1000, registry.Disconnect("c1")!.Revision);
    }

    [Fact]
    public void Without_a_clock_revisions_keep_counting_from_one()
    {
        var registry = new ChatPresenceRegistry();
        Assert.Equal(1, registry.Join(1, "a", "c1", 5)!.Revision);
        Assert.Equal(2, registry.NextRevision());
    }

    [Fact]
    public void Snapshot_marks_users_connected_elsewhere_online_with_their_preference()
    {
        var registry = new ChatPresenceRegistry();
        registry.Join(1, "local", "c1", 5);
        registry.SetPreference(2, "remote", "Busy", 3);
        var snapshot = registry.Snapshot([(1, "local", "Online", 0), (2, "remote", "Online", 0), (3, "gone", "Online", 0)], new HashSet<int> { 2 });
        Assert.Equal(("Online", true), (snapshot.Users[0].Status, snapshot.Users[0].IsOnline));
        Assert.Equal(("Busy", true), (snapshot.Users[1].Status, snapshot.Users[1].IsOnline));
        Assert.Equal(("Offline", false), (snapshot.Users[2].Status, snapshot.Users[2].IsOnline));
    }

    [Fact]
    public void Backplane_setting_is_validated_and_redis_requires_a_connection_string()
    {
        Assert.False(RealtimeBackplane.IsRedis(Config(new())));
        Assert.False(RealtimeBackplane.IsRedis(Config(new() { ["Realtime:Backplane"] = "inprocess" })));
        Assert.True(RealtimeBackplane.IsRedis(Config(new() { ["Realtime:Backplane"] = "Redis" })));
        Assert.Throws<InvalidOperationException>(() => RealtimeBackplane.IsRedis(Config(new() { ["Realtime:Backplane"] = "Azure" })));
        Assert.Throws<InvalidOperationException>(() => RealtimeRedisOptions.Read(Config(new())));
        var options = RealtimeRedisOptions.Read(Config(new() { ["Realtime:Redis:ConnectionString"] = "localhost:6379", ["Realtime:Redis:Environment"] = "Prod" }));
        Assert.Equal("taskrite:prod:rt:", options.Prefix);
        Assert.Equal("taskrite:prod:rt:user:7", options.UserInstances(7).ToString());
    }

    [Fact]
    public void Single_instance_lease_is_waived_only_for_declared_multi_instance()
    {
        var saas = new RealtimeSingleInstanceLease(Config(new() { ["Deployment:Mode"] = "SaaS" }));
        var multi = new RealtimeSingleInstanceLease(Config(new() { ["Deployment:Mode"] = "SaaS", ["Deployment:MultiInstance"] = "true" }));
        Assert.True(Required(saas));
        Assert.False(Required(multi));
    }

    private static bool Required(RealtimeSingleInstanceLease lease)
        => (bool)typeof(RealtimeSingleInstanceLease).GetField("_required", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lease)!;

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void SetUtcNow(DateTimeOffset value) => _now = value;
    }
}
