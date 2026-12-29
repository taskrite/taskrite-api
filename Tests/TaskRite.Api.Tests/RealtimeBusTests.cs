using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Messages.Models;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Realtime;
using Xunit;

namespace TaskRite.Api.Tests;

// Two lifetime managers on one InProcessRealtimeBus behave like two API instances sharing SQL.
public sealed class RealtimeBusTests
{
    [Fact]
    public async Task Group_event_published_on_one_instance_reaches_members_on_the_other_exactly_once()
    {
        var cluster = new Cluster();
        var onA = await cluster.A.Connect(1);
        var onB = await cluster.B.Connect(2);

        await cluster.A.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 10, title = "x" }]);

        Assert.Equal("TaskUpdated:[{\"productId\":10,\"title\":\"x\"}]\n", await cluster.A.Read(onA.ConnectionId));
        Assert.Equal("TaskUpdated:[{\"productId\":10,\"title\":\"x\"}]\n", await cluster.B.Read(onB.ConnectionId));
        Assert.False(cluster.A.HasMore(onA.ConnectionId));
        Assert.False(cluster.B.HasMore(onB.ConnectionId));
    }

    [Fact]
    public async Task Receiving_instance_rechecks_authority_even_without_a_revoke_message()
    {
        var cluster = new Cluster();
        await cluster.A.Connect(1);
        var onB = await cluster.B.Connect(2);
        cluster.Auth.Revoked.Add(2); // SQL already says "removed"; no revoke intent was sent.

        await cluster.A.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 10 }]);

        Assert.False(cluster.B.HasMore(onB.ConnectionId));
        cluster.Auth.Revoked.Clear();
        await cluster.A.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 10 }]);
        Assert.False(cluster.B.HasMore(onB.ConnectionId)); // membership was pruned on B
    }

    [Fact]
    public async Task Product_revocation_on_one_instance_cleans_up_the_users_connections_everywhere()
    {
        var cluster = new Cluster();
        await cluster.A.Connect(1);
        var onB = await cluster.B.Connect(2);

        Assert.True(await cluster.A.Manager.RevokeProductAsync(10, 2, () => Task.FromResult(true)));

        Assert.StartsWith("DashboardAccessChanged:", await cluster.B.Read(onB.ConnectionId));
        var checks = cluster.Auth.ChecksFor(2);
        await cluster.A.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 10 }]);
        Assert.False(cluster.B.HasMore(onB.ConnectionId));
        Assert.Equal(checks, cluster.Auth.ChecksFor(2)); // B dropped the membership, so it no longer considers the user
    }

    [Fact]
    public async Task Deleting_a_product_removes_everyone_from_its_groups_on_every_instance()
    {
        var cluster = new Cluster();
        var onA = await cluster.A.Connect(1);
        var onB = await cluster.B.Connect(2);

        Assert.True(await cluster.A.Manager.RevokeDeletedProductAsync(10, () => Task.FromResult(true)));

        Assert.StartsWith("DashboardAccessChanged:", await cluster.A.Read(onA.ConnectionId));
        Assert.StartsWith("DashboardAccessChanged:", await cluster.B.Read(onB.ConnectionId));
        var checks = (cluster.Auth.ChecksFor(1), cluster.Auth.ChecksFor(2));
        await cluster.A.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 10 }]);
        Assert.False(cluster.A.HasMore(onA.ConnectionId));
        Assert.False(cluster.B.HasMore(onB.ConnectionId));
        Assert.Equal(checks, (cluster.Auth.ChecksFor(1), cluster.Auth.ChecksFor(2)));
    }

    [Fact]
    public async Task A_product_that_was_not_deleted_keeps_its_groups()
    {
        var cluster = new Cluster();
        var onA = await cluster.A.Connect(1);

        Assert.False(await cluster.A.Manager.RevokeDeletedProductAsync(10, () => Task.FromResult(false)));

        await cluster.A.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 10 }]);
        Assert.StartsWith("TaskUpdated:", await cluster.A.Read(onA.ConnectionId));
    }

    [Fact]
    public async Task Unchanged_revocation_is_not_published()
    {
        var cluster = new Cluster();
        var onB = await cluster.B.Connect(2);
        await cluster.A.Connect(1);
        Assert.False(await cluster.A.Manager.RevokeProductAsync(10, 2, () => Task.FromResult(false)));
        Assert.False(cluster.B.HasMore(onB.ConnectionId));
    }

    [Fact]
    public async Task Connection_and_user_targets_are_delivered_by_the_owning_instance()
    {
        var cluster = new Cluster();
        var onA = await cluster.A.Connect(1);
        var onB = await cluster.B.Connect(2);

        await cluster.A.Manager.SendConnectionAsync(onB.ConnectionId, "Ping", ["direct"]);
        Assert.Equal("Ping:[\"direct\"]\n", await cluster.B.Read(onB.ConnectionId));
        Assert.False(cluster.A.HasMore(onA.ConnectionId));

        await cluster.A.Manager.SendUserAsync("2", "Ping", ["user"]);
        Assert.Equal("Ping:[\"user\"]\n", await cluster.B.Read(onB.ConnectionId));

        await cluster.B.Manager.SendAllAsync("Broadcast", [1]);
        Assert.Equal("Broadcast:[1]\n", await cluster.A.Read(onA.ConnectionId));
        Assert.Equal("Broadcast:[1]\n", await cluster.B.Read(onB.ConnectionId));
    }

    [Fact]
    public async Task Single_instance_has_no_peers_and_publishes_nothing()
    {
        var bus = new CountingBus();
        var single = new Node(new Authorization(), bus);
        var c = await single.Connect(1);
        await single.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 10 }]);
        Assert.Equal("TaskUpdated:[{\"productId\":10}]\n", await single.Read(c.ConnectionId));
        Assert.Equal(0, bus.Published);
    }

    [Fact]
    public async Task Malformed_or_future_intents_are_dropped()
    {
        var cluster = new Cluster();
        var onB = await cluster.B.Connect(2);
        await cluster.B.Manager.HandleRemoteAsync(new RealtimeEnvelope(1, "peer", RealtimeEnvelopeKinds.Group, ["product_10"], null, "TaskUpdated", "{not json", null, 10));
        await cluster.B.Manager.HandleRemoteAsync(new RealtimeEnvelope(2, "peer", RealtimeEnvelopeKinds.Group, ["product_10"], null, "TaskUpdated", "[1]", null, 10));
        await cluster.B.Manager.HandleRemoteAsync(new RealtimeEnvelope(
            1,
            cluster.B.Manager.InstanceId,
            RealtimeEnvelopeKinds.Group,
            ["product_10"],
            null,
            "TaskUpdated",
            "[{\"productId\":10}]",
            null,
            10));
        Assert.False(cluster.B.HasMore(onB.ConnectionId));
    }

    [Fact]
    public void Codec_rehydrates_types_the_checks_inspect_and_keeps_the_wire_json()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var call = new CallView(Guid.NewGuid(), 5, 10, 1, 2, [new CallMember(2, "a", null)], "Ringing", DateTimeOffset.UnixEpoch, null, true, 3);
        var signal = new CallSignal(Guid.NewGuid(), 1, "offer", Sdp: "v=0");
        var notification = new NotificationDto { Id = 1, Title = "t", ActionUrl = "/tasks?productId=10", Icon = "calendar-clock", Timestamp = new DateTime(2026, 1, 1) };
        var file = new CdnRealtimeEvent(10, 7, "tasks", 3, "a.txt");
        object?[] args = [call, signal, notification, file, new { productId = 10 }, null];

        var (json, types) = RealtimeArgsCodec.Encode(args, options);
        Assert.Equal(new string?[] { nameof(CallView), nameof(CallSignal), nameof(NotificationDto), nameof(CdnRealtimeEvent), null, null }, types);
        var decoded = RealtimeArgsCodec.Decode(json, types, options);
        Assert.NotNull(decoded);
        var (wire, checks) = decoded.Value;

        // Same JSON value; re-written strings may differ only in escaping (e.g. "+" as +).
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(JsonSerializer.Serialize(wire, options))));
        Assert.Equal(call.GroupId, Assert.IsType<CallView>(checks[0]).GroupId);
        Assert.Equal(signal.CallId, Assert.IsType<CallSignal>(checks[1]).CallId);
        Assert.Equal(notification.ActionUrl, Assert.IsType<NotificationDto>(checks[2]).ActionUrl);
        Assert.Equal(file, Assert.IsType<CdnRealtimeEvent>(checks[3]));
        Assert.Equal(10, ((JsonElement)checks[4]!).GetProperty("productId").GetInt32());
        Assert.Null(checks[5]);
        Assert.Null(wire[5]);
        Assert.Null(RealtimeArgsCodec.Decode("{}", null, options));
    }

    [Fact]
    public async Task Session_revocation_closes_only_that_sessions_sockets_on_peer_instances()
    {
        var cluster = new Cluster();
        await cluster.A.Connect(1);
        var revoked = Guid.NewGuid();
        var target = await cluster.B.Connect(2, revoked);
        var otherDevice = await cluster.B.Connect(2);

        await cluster.A.Manager.PublishSessionRevokedAsync(2, revoked);

        // HubConnectionContext.Abort completes asynchronously.
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            while (!target.ConnectionAborted.IsCancellationRequested)
                await Task.Delay(10, timeout.Token);
        await Task.Delay(50);
        Assert.False(otherDevice.ConnectionAborted.IsCancellationRequested);
        Assert.Equal(new[] { (2, revoked) }, cluster.B.Sessions.Evicted);
        Assert.Empty(cluster.A.Sessions.Evicted); // the origin evicted in RevokeAsync itself
    }

    [Fact]
    public async Task Availability_preference_is_kept_current_on_peers()
    {
        var cluster = new Cluster();
        var onB = await cluster.B.Connect(2);
        cluster.B.Presence.Join(2, "bob", onB.ConnectionId, 5);
        await cluster.A.Connect(1);

        await cluster.B.Manager.HandleRemoteAsync(new RealtimeEnvelope(1, cluster.A.Manager.InstanceId, RealtimeEnvelopeKinds.PresencePreference,
            UserId: 2, Username: "bob", Preference: "Busy", PreferenceVersion: 4));
        var snapshot = cluster.B.Presence.Snapshot([(2, "bob", "Online", 0)]);
        Assert.Equal("Busy", snapshot.Users.Single().Status);

        await cluster.B.Manager.HandleRemoteAsync(new RealtimeEnvelope(1, cluster.A.Manager.InstanceId, RealtimeEnvelopeKinds.PresencePreference,
            UserId: 2, Username: "bob", Preference: "Invalid", PreferenceVersion: 5));
        Assert.Equal("Busy", cluster.B.Presence.Snapshot([(2, "bob", "Online", 0)]).Users.Single().Status);
    }

    [Fact]
    public void Envelope_survives_the_networked_wire_format()
    {
        var envelope = new RealtimeEnvelope(1, "a", RealtimeEnvelopeKinds.RevokeSession, ["t"], ["x"], "M", "[1]", ["CallView"], 10, 11, 12, 13, Guid.NewGuid(), "u", "Busy", 9);
        var copy = JsonSerializer.Deserialize<RealtimeEnvelope>(JsonSerializer.Serialize(envelope))!;
        Assert.Equal(JsonSerializer.Serialize(envelope), JsonSerializer.Serialize(copy));
        Assert.Equal(envelope.SessionId, copy.SessionId);
    }

    private sealed class Cluster
    {
        public readonly Authorization Auth = new();
        public readonly Node A, B;

        public Cluster()
        {
            var bus = new InProcessRealtimeBus(NullLogger<InProcessRealtimeBus>.Instance);
            A = new Node(Auth, bus);
            B = new Node(Auth, bus);
        }
    }

    private sealed class Node
    {
        public readonly RevocableHubLifetimeManager Manager;
        public readonly Sessions Sessions = new();
        public readonly ChatPresenceRegistry Presence = new();
        private readonly Dictionary<string, PipeReader> _readers = [];

        public Node(Authorization auth, IRealtimeBus bus)
            => Manager = new(NullLogger<DefaultHubLifetimeManager<GeneralHub>>.Instance, auth, new Topology(), Presence,
                new ServiceCollection().BuildServiceProvider(), Sessions, bus);

        public async Task<HubConnectionContext> Connect(int user, Guid? session = null)
        {
            var output = new Pipe();
            var input = new Pipe();
            var id = Guid.NewGuid().ToString("N");
            var connection = new DefaultConnectionContext(id) { Transport = new Duplex(input.Reader, output.Writer) };
            connection.Features.Set<IConnectionUserFeature>(new UserFeature
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, user.ToString()), new Claim("sid", (session ?? Guid.NewGuid()).ToString())],
                    "fixture"))
            });
            var context = new HubConnectionContext(
                connection,
                new HubConnectionContextOptions(),
                NullLoggerFactory.Instance)
            { Protocol = new TargetProtocol(), UserIdentifier = user.ToString() };
            _readers.Add(id, output.Reader);
            await Manager.OnConnectedAsync(context);
            await Manager.AddToGroupAsync(context.ConnectionId, "product_10");
            return context;
        }

        public async Task<string> Read(string id)
        {
            var reader = _readers[id];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var result = await reader.ReadAsync(timeout.Token);
            var text = Encoding.UTF8.GetString(result.Buffer.ToArray());
            reader.AdvanceTo(result.Buffer.End);
            return text;
        }

        public bool HasMore(string id)
        {
            var reader = _readers[id];
            if (!reader.TryRead(out var result))
                return false;
            reader.AdvanceTo(result.Buffer.Start);
            return !result.Buffer.IsEmpty;
        }
    }

    private sealed class CountingBus : IRealtimeBus
    {
        public int Published;
        public bool HasPeers(string instanceId) => false;

        public Task PublishAsync(RealtimeEnvelope envelope, CancellationToken cancellationToken)
        {
            Published++;
            return Task.CompletedTask;
        }

        public IDisposable Subscribe(string instanceId, Func<RealtimeEnvelope, Task> handler) => new MemoryStream();
    }

    private sealed class Authorization : IRealtimeGroupAuthorization
    {
        public readonly HashSet<int> Revoked = [];
        private readonly Dictionary<int, int> _checks = [];

        public int ChecksFor(int user)
        {
            lock (_checks)
                return _checks.GetValueOrDefault(user);
        }

        public Task<RealtimeGroupScope?> AuthorizeAsync(string group, int user, CancellationToken ct)
        {
            lock (_checks)
                _checks[user] = _checks.GetValueOrDefault(user) + 1;
            return Task.FromResult<RealtimeGroupScope?>(Revoked.Contains(user) ? null : new(10));
        }

        public Task<bool> CanReceiveAsync(string method, RealtimeGroupScope scope, int user, CancellationToken ct)
            => Task.FromResult(!Revoked.Contains(user));
    }

    private sealed class Sessions : IAuthSessionValidator
    {
        public readonly List<(int User, Guid Session)> Evicted = [];
        public Task<bool> IsActiveAsync(ClaimsPrincipal? p, CancellationToken ct = default) => Task.FromResult(true);
        public Task RevokeAsync(ClaimsPrincipal p, CancellationToken ct = default) => Task.CompletedTask;
        public void EvictCachedSession(int userId, Guid sessionId) => Evicted.Add((userId, sessionId));
    }

    private sealed class Topology : IRealtimeTopologyGuard
    {
        public Task EnsureAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class UserFeature : IConnectionUserFeature
    {
        public ClaimsPrincipal? User { get; set; }
    }

    private sealed record Duplex(PipeReader Input, PipeWriter Output) : IDuplexPipe;

    // Writes "Target:<arguments JSON>" so tests see exactly what each connection would receive.
    private sealed class TargetProtocol : IHubProtocol
    {
        public string Name => "fixture";
        public int Version => 1;
        public TransferFormat TransferFormat => TransferFormat.Text;
        public bool IsVersionSupported(int version) => true;

        public bool TryParseMessage(ref ReadOnlySequence<byte> input, IInvocationBinder binder, [NotNullWhen(true)] out HubMessage? message)
        {
            message = null;
            return false;
        }

        public ReadOnlyMemory<byte> GetMessageBytes(HubMessage message)
        {
            var invocation = (InvocationMessage)message;
            return Encoding.UTF8.GetBytes(invocation.Target + ":" + JsonSerializer.Serialize(invocation.Arguments, new JsonSerializerOptions(JsonSerializerDefaults.Web)) + "\n");
        }

        public void WriteMessage(HubMessage message, IBufferWriter<byte> output) => output.Write(GetMessageBytes(message).Span);
    }
}
