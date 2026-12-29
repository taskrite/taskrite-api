using System.Collections.Concurrent;
using TaskRite.Api.Infrastructure.Realtime;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ChatPresenceRegistryTests
{
    [Fact]
    public void MultipleConnections_StayOnlineUntilLastConnectionLeaves()
    {
        var registry = new ChatPresenceRegistry();
        var online = registry.Join(7, "ada", "tab-a", 11);
        Assert.NotNull(online);
        Assert.True(online.IsOnline);
        Assert.Null(registry.Join(7, "ada", "tab-b", 11));
        Assert.Null(registry.Leave("tab-a", 11));
        Assert.True(registry.Snapshot([(7, "ada", "Online", 0)]).Users.Single().IsOnline);

        var offline = registry.Disconnect("tab-b");
        Assert.NotNull(offline);
        Assert.False(offline.IsOnline);
        Assert.True(offline.Revision > online.Revision);
        Assert.False(registry.Snapshot([(7, "ada", "Online", 0)]).Users.Single().IsOnline);
    }

    [Fact]
    public void MultipleGroupsAndDuplicateJoins_DoNotEmitDuplicateTransitions()
    {
        var registry = new ChatPresenceRegistry();
        Assert.NotNull(registry.Join(7, "ada", "device-a", 11));
        Assert.Null(registry.Join(7, "ada", "device-a", 11));
        Assert.Null(registry.Join(7, "ada", "device-a", 12));
        Assert.Null(registry.Leave("device-a", 11));
        Assert.NotNull(registry.Leave("device-a", 12));
        Assert.Null(registry.Disconnect("device-a"));
    }

    [Fact]
    public void Reconnect_ReconcilesNewConnectionAfterDisconnect()
    {
        var registry = new ChatPresenceRegistry();
        var first = registry.Join(7, "ada", "old", 11)!;
        var offline = registry.Disconnect("old")!;
        var online = registry.Join(7, "ada", "new", 11)!;
        Assert.True(first.Revision < offline.Revision && offline.Revision < online.Revision);
        Assert.True(registry.Snapshot([(7, "ada", "Online", 0)]).Users.Single().IsOnline);
    }

    [Fact]
    public void ConcurrentTabs_EmitOneOnlineAndOneOfflineTransition()
    {
        var registry = new ChatPresenceRegistry();
        var onlineChanges = new ConcurrentBag<PresenceChange>();
        Parallel.For(0, 24, index =>
        {
            var change = registry.Join(7, "ada", $"tab-{index}", 11);
            if (change is not null)
                onlineChanges.Add(change);
        });
        Assert.Single(onlineChanges);
        Assert.True(registry.Snapshot([(7, "ada", "Online", 0), (8, "berk", "Online", 0)]).Users.Single(user => user.UserId == 7).IsOnline);
        Assert.False(registry.Snapshot([(7, "ada", "Online", 0), (8, "berk", "Online", 0)]).Users.Single(user => user.UserId == 8).IsOnline);

        var offlineChanges = new ConcurrentBag<PresenceChange>();
        Parallel.For(0, 24, index =>
        {
            var change = registry.Disconnect($"tab-{index}");
            if (change is not null)
                offlineChanges.Add(change);
        });
        Assert.Single(offlineChanges);
        Assert.True(offlineChanges.Single().Revision > onlineChanges.Single().Revision);
    }

    [Fact]
    public void ManualPreferenceAndCallOverrideRestoreLastPreference()
    {
        var registry = new ChatPresenceRegistry();
        registry.SetPreference(7, "ada", "Busy", 1);
        registry.Join(7, "ada", "tab-a", 11);
        Assert.Equal("Busy", registry.Snapshot([(7, "ada", "Busy", 1)]).Users.Single().Status);
        var call = Guid.NewGuid();
        var started = registry.SetCallState(call, [7, 8], true);
        Assert.Single(started);
        Assert.Equal("InCall", started[0].Status);
        Assert.Empty(registry.SetCallState(call, [7, 8], true));
        Assert.Null(registry.SetPreference(7, "ada", "Away", 2));
        Assert.Null(registry.SetPreference(7, "ada", "Busy", 1));
        Assert.Equal("InCall", registry.Snapshot([(7, "ada", "Away", 2)]).Users.Single().Status);
        var ended = registry.SetCallState(call, [7, 8], false);
        Assert.Single(ended);
        Assert.Equal("Away", ended[0].Status);
        Assert.Empty(registry.SetCallState(call, [7, 8], false));
        registry.Disconnect("tab-a");
        Assert.Equal("Offline", registry.Snapshot([(7, "ada", "Away", 2)]).Users.Single().Status);
        registry.Join(7, "ada", "tab-b", 11);
        Assert.Equal("Away", registry.Snapshot([(7, "ada", "Away", 2)]).Users.Single().Status);
    }
}
