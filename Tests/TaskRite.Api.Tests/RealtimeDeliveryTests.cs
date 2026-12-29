using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Realtime;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RealtimeDeliveryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    public async Task Protected_event_inspects_once_and_still_authorizes_every_recipient(int count)
    {
        var f = new Fixture();
        for (var i = 0; i < count; i++)
            await f.Connect(i + 1);
        var payload = new CountingPayload();
        await f.Manager.SendGroupAsync("product_10", "TaskUpdated", [payload]);
        Assert.Equal(1, payload.Reads);
        Assert.Equal(count, f.Auth.ReceiveChecks);
        Assert.Equal(count * 2, f.Auth.ScopeChecks); // join and fresh event checks
    }

    [Fact]
    public async Task Multiple_groups_share_only_this_events_inspection_and_next_event_is_fresh()
    {
        var f = new Fixture();
        var c = await f.Connect(1);
        await f.Manager.AddToGroupAsync(c.ConnectionId, "product_alias");
        var payload = new CountingPayload();
        await f.Manager.SendGroupsAsync(["product_10", "product_alias"], "TaskUpdated", [payload]);
        Assert.Equal(1, payload.Reads);
        await f.Manager.SendGroupAsync("product_10", "TaskUpdated", [payload]);
        Assert.Equal(2, payload.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Broadcast_does_not_reinspect_for_each_recipient(bool except)
    {
        var f = new Fixture();
        for (var i = 1; i <= 10; i++)
            await f.Connect(i);
        var payload = new CountingPayload();
        if (except)
            await f.Manager.SendAllExceptAsync("TaskUpdated", [payload], []);
        else
            await f.Manager.SendAllAsync("TaskUpdated", [payload]);
        Assert.Equal(1, payload.Reads);
    }

    [Fact]
    public async Task Product_mismatch_and_malformed_fields_fail_before_any_enqueue()
    {
        var f = new Fixture();
        await f.Connect(1);
        await f.Connect(2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = 20 }]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = "malformed" }]));
        Assert.Equal(0, f.Auth.ReceiveChecks);
    }

    [Fact]
    public async Task Missing_null_and_nonobject_payload_keep_the_existing_group_behavior()
    {
        var f = new Fixture();
        await f.Connect(1);
        foreach (var payload in new object?[] { null, new { value = 1 }, "message", new[] { 1, 2 } })
            await f.Manager.SendGroupAsync("product_10", "Notice", [payload]);
        Assert.Equal(4, f.Auth.ReceiveChecks);
    }

    [Fact]
    public async Task Revoked_user_and_session_are_removed_before_payload_inspection_and_reconnect_denied()
    {
        var f = new Fixture();
        var tab1 = await f.Connect(1);
        await f.Connect(1);
        await f.Connect(2);
        f.Auth.Revoked.Add(1);
        f.Sessions.Revoked.Add(2);
        var payload = new CountingPayload();
        await f.Manager.SendGroupAsync("product_10", "TaskUpdated", [payload]);
        Assert.Equal(0, payload.Reads);
        Assert.Equal(0, f.Auth.ReceiveChecks);
        await Assert.ThrowsAsync<HubException>(() => f.Manager.AddToGroupAsync(tab1.ConnectionId, "product_10"));
        var reconnect = await f.NewConnection(1);
        await Assert.ThrowsAsync<HubException>(() => f.Manager.AddToGroupAsync(reconnect.ConnectionId, "product_10"));
        // Malformed payload is still not inspected when no authorized recipient remains.
        await f.Manager.SendGroupAsync("product_10", "TaskUpdated", [new { productId = "bad" }]);
    }

    [Fact]
    public async Task Revoke_commit_and_enqueue_are_ordered_by_the_existing_global_gate()
    {
        var f = new Fixture();
        await f.Connect(1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoke = f.Manager.RevokeProductAsync(10, 1, async () =>
        {
            entered.SetResult();
            await release.Task;
            f.Auth.Revoked.Add(1);
            return true;
        });
        await entered.Task;
        var payload = new CountingPayload();
        var send = f.Manager.SendGroupAsync("product_10", "TaskUpdated", [payload]);
        Assert.False(send.IsCompleted);
        release.SetResult();
        await revoke;
        await send;
        Assert.Equal(0, payload.Reads);
        Assert.Equal(0, f.Auth.ReceiveChecks);
    }

    [Fact]
    public async Task Multiple_tabs_receive_events_in_existing_send_order()
    {
        var f = new Fixture();
        var a = await f.Connect(1);
        var b = await f.Connect(1);
        await f.Manager.SendGroupAsync("product_10", "First", [new { productId = 10 }]);
        await f.Manager.SendGroupAsync("product_10", "Second", [new { productId = 10 }]);
        Assert.Equal("First\nSecond\n", await f.Read(a.ConnectionId));
        Assert.Equal("First\nSecond\n", await f.Read(b.ConnectionId));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    public void Isolated_inspection_allocation_comparison(int recipients)
    {
        var metadata = typeof(RevocableHubLifetimeManager).Assembly.GetType("TaskRite.Api.Hubs.RealtimeMessage", throwOnError: true)!;
        var inspect = metadata.GetMethod("PayloadProduct", BindingFlags.NonPublic | BindingFlags.Static)!;
        var product = metadata.GetProperty("Product")!;
        var inspectOnce = inspect.CreateDelegate<Func<object?[], int?>>();
        var argument = Expression.Parameter(typeof(object[]));
        var construct = Expression.Lambda<Func<object?[], object>>(
            Expression.Convert(Expression.New(metadata.GetConstructors()[0], Expression.Constant("TaskUpdated"), argument), typeof(object)), argument).Compile();
        var instance = Expression.Parameter(typeof(object));
        var getProduct = Expression.Lambda<Func<object, int?>>(
            Expression.Property(Expression.Convert(instance, metadata), product), instance).Compile();
        const int events = 1000;
        var payload = new CountingPayload();
        object?[] args = [payload];
        void Before()
        {
            for (var e = 0; e < events; e++)
                for (var r = 0; r < recipients; r++)
                    inspectOnce(args);
        }
        void After()
        {
            for (var e = 0; e < events; e++)
            {
                var cache = construct(args);
                for (var r = 0; r < recipients; r++)
                    getProduct(cache);
            }
        }
        Before();
        After();
        payload.Reads = 0;
        var begin = GC.GetAllocatedBytesForCurrentThread();
        Before();
        var before = GC.GetAllocatedBytesForCurrentThread() - begin;
        var readsBefore = payload.Reads;
        payload.Reads = 0;
        begin = GC.GetAllocatedBytesForCurrentThread();
        After();
        var after = GC.GetAllocatedBytesForCurrentThread() - begin;
        Assert.Equal(events * recipients, readsBefore);
        Assert.Equal(events, payload.Reads);
        if (recipients > 1)
            Assert.True(after < before);
        output.WriteLine(
            $"INSPECTION_BENCH recipients={recipients} events={events} before_bytes={before} after_bytes={after} before_reads={readsBefore} after_reads={payload.Reads}");
    }

    [Fact]
    public async Task Direct_user_and_connection_lists_share_metadata_but_keep_fresh_scope_checks()
    {
        var f = new Fixture();
        var a = await f.Connect(1);
        var b = await f.Connect(2);
        var payload = new CountingPayload();
        await f.Manager.SendConnectionsAsync([a.ConnectionId, b.ConnectionId], "TaskUpdated", [payload]);
        Assert.Equal(1, payload.Reads);
        await f.Manager.SendUsersAsync(["1", "2"], "TaskUpdated", [payload]);
        Assert.Equal(2, payload.Reads);
        Assert.Equal(4, f.Auth.ReceiveChecks);
    }

    public sealed class CountingPayload
    {
        public int Reads;

        public int productId
        {
            get
            {
                Reads++;
                return 10;
            }
        }
    }

    private sealed class Fixture
    {
        public readonly Authorization Auth = new();
        public readonly Sessions Sessions = new();
        public readonly RevocableHubLifetimeManager Manager;
        private readonly Dictionary<string, PipeReader> _readers = [];

        public Fixture() => Manager = new(NullLogger<DefaultHubLifetimeManager<GeneralHub>>.Instance, Auth,
            new Topology(), new ChatPresenceRegistry(), new ServiceCollection().BuildServiceProvider(), Sessions);

        public async Task<HubConnectionContext> NewConnection(int user)
        {
            var output = new Pipe();
            var input = new Pipe();
            var id = Guid.NewGuid().ToString("N");
            var connection = new DefaultConnectionContext(id) { Transport = new Duplex(input.Reader, output.Writer) };
            connection.Features.Set<IConnectionUserFeature>(new UserFeature
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "fixture"))
            });
            var context = new HubConnectionContext(connection, new HubConnectionContextOptions(), NullLoggerFactory.Instance)
            { Protocol = new TargetProtocol(), UserIdentifier = user.ToString() };
            _readers.Add(id, output.Reader);
            await Manager.OnConnectedAsync(context);
            return context;
        }

        public async Task<HubConnectionContext> Connect(int user)
        {
            var c = await NewConnection(user);
            await Manager.AddToGroupAsync(c.ConnectionId, "product_10");
            return c;
        }

        public async Task<string> Read(string id)
        {
            var reader = _readers[id];
            var result = await reader.ReadAsync();
            var text = Encoding.UTF8.GetString(result.Buffer.ToArray());
            reader.AdvanceTo(result.Buffer.End);
            return text;
        }
    }

    private sealed class Authorization : IRealtimeGroupAuthorization
    {
        public readonly HashSet<int> Revoked = [];
        public int ScopeChecks, ReceiveChecks;

        public Task<RealtimeGroupScope?> AuthorizeAsync(string group, int user, CancellationToken ct)
        {
            ScopeChecks++;
            return Task.FromResult<RealtimeGroupScope?>(Revoked.Contains(user) ? null : new(10));
        }

        public Task<bool> CanReceiveAsync(string method, RealtimeGroupScope scope, int user, CancellationToken ct)
        {
            ReceiveChecks++;
            return Task.FromResult(!Revoked.Contains(user));
        }
    }

    private sealed class Sessions : IAuthSessionValidator
    {
        public readonly HashSet<int> Revoked = [];

        public Task<bool> IsActiveAsync(ClaimsPrincipal? p, CancellationToken ct = default)
            => Task.FromResult(!Revoked.Contains(int.Parse(p!.FindFirst(ClaimTypes.NameIdentifier)!.Value)));

        public Task RevokeAsync(ClaimsPrincipal p, CancellationToken ct = default) => Task.CompletedTask;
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

    // No payload serialization in the transport: getter counts measure inspection alone.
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

        public ReadOnlyMemory<byte> GetMessageBytes(HubMessage message) => Encoding.UTF8.GetBytes(((InvocationMessage)message).Target + "\n");
        public void WriteMessage(HubMessage message, IBufferWriter<byte> output) => output.Write(GetMessageBytes(message).Span);
    }
}
