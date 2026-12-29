using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Infrastructure.Common.Sql;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messages.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Hubs;

// All existing IHubContext/Hub group publishers pass through this boundary.
// The gate orders fresh joins, revocation commits and enqueueing group payloads.
// With a realtime bus, every public send is also published as an intent; peers replay it through
// the same protected paths for their own connections only.
public sealed class RevocableHubLifetimeManager : DefaultHubLifetimeManager<GeneralHub>, IRealtimeMembershipRevoker
{
    // A slow client must not hold the gate, and with it all realtime traffic, for longer than this.
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RemoteIntentTimeout = TimeSpan.FromSeconds(30);

    private readonly ILogger _logger;
    private readonly IRealtimeGroupAuthorization _authorization;
    private readonly IRealtimeTopologyGuard _topology;
    private readonly ChatPresenceRegistry _presence;
    private readonly IServiceProvider _services;
    private readonly IAuthSessionValidator _sessions;
    private readonly IRealtimeBus? _bus;
    private readonly JsonSerializerOptions _json;
    private readonly RealtimeIntentPublisher _intents;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Entry> _connections = new(StringComparer.Ordinal);
    private IDisposable? _subscription;
    private int _subscribed;

    public RevocableHubLifetimeManager(
        ILogger<DefaultHubLifetimeManager<GeneralHub>> logger,
        IRealtimeGroupAuthorization authorization,
        IRealtimeTopologyGuard topology,
        ChatPresenceRegistry presence,
        IServiceProvider services,
        IAuthSessionValidator sessions,
        IRealtimeBus? bus = null,
        IOptions<JsonHubProtocolOptions>? hubJson = null,
        RealtimeInstance? instance = null) : base(logger)
    {
        _logger = logger;
        _authorization = authorization;
        _topology = topology;
        _presence = presence;
        _services = services;
        _sessions = sessions;
        _bus = bus;
        _json = hubJson?.Value.PayloadSerializerOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);
        InstanceId = instance?.Id ?? Guid.NewGuid().ToString("N");
        _intents = new RealtimeIntentPublisher(bus, InstanceId, _json, logger);
    }

    public string InstanceId { get; }

    private sealed class Entry(HubConnectionContext connection, int userId)
    {
        public HubConnectionContext Connection { get; } = connection;
        public string ConnectionId => Connection.ConnectionId;
        public int UserId { get; } = userId;
        public Dictionary<string, RealtimeGroupScope> Groups { get; } = new(StringComparer.Ordinal);
    }

    // ---- Connections and group membership -----------------------------------------------------

    public override async Task OnConnectedAsync(HubConnectionContext connection)
    {
        EnsureSubscribed();
        await _gate.WaitAsync();
        try
        {
            await base.OnConnectedAsync(connection);
            int.TryParse(connection.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? connection.User?.FindFirstValue("sub"), out var userId);
            _connections[connection.ConnectionId] = new Entry(connection, userId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public override async Task OnDisconnectedAsync(HubConnectionContext connection)
    {
        PresenceChange? change;
        await _gate.WaitAsync();
        try
        {
            _connections.Remove(connection.ConnectionId);
            change = _presence.Disconnect(connection.ConnectionId);
            await base.OnDisconnectedAsync(connection);
        }
        finally
        {
            _gate.Release();
        }
        if (change != null)
            await PublishPresenceAsync([change]);
    }

    public override Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        => RunGatedAsync(async changes =>
        {
            await _topology.EnsureAsync(cancellationToken);
            if (!_connections.TryGetValue(connectionId, out var entry))
                return;
            if (!await CanUseSessionAsync(entry, cancellationToken))
            {
                entry.Connection.Abort();
                throw new HubException("Authentication session expired or revoked.");
            }
            var scope = await _authorization.AuthorizeAsync(groupName, entry.UserId, cancellationToken)
                ?? throw new HubException("Realtime group access denied.");
            await base.AddToGroupAsync(connectionId, groupName, cancellationToken);
            entry.Groups[groupName] = scope;
            if (scope.ChatGroupId is { } chatGroupId
                && _presence.Join(entry.UserId, entry.Connection.User?.Identity?.Name ?? string.Empty, connectionId, chatGroupId) is { } change)
                changes.Add(change);
        }, cancellationToken);

    public override Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        => RunGatedAsync(async changes =>
        {
            await base.RemoveFromGroupAsync(connectionId, groupName, cancellationToken);
            if (_connections.TryGetValue(connectionId, out var entry) && entry.Groups.Remove(groupName, out var scope))
                LeaveChat(entry, scope, changes);
        }, cancellationToken);

    // ---- Revocation ---------------------------------------------------------------------------

    public async Task<bool> RevokeProductAsync(int productId, int userId, Func<Task<bool>> mutation, CancellationToken cancellationToken = default)
    {
        var changed = false;
        await RunGatedAsync(async changes =>
        {
            await _topology.EnsureAsync(cancellationToken);
            changed = await mutation();
            if (changed)
                await RevokeProductLocallyAsync(productId, userId, changes);
        }, cancellationToken);
        // Peers clean up their memberships; their sends already recheck SQL, so this is not the security boundary.
        if (changed)
            await _intents.PublishAsync(new RealtimeEnvelope(RealtimeEnvelope.CurrentVersion, InstanceId,
                RealtimeEnvelopeKinds.RevokeProduct, ProductId: productId, UserId: userId));
        return changed;
    }

    public async Task<bool> RevokeDeletedProductAsync(int productId, Func<Task<bool>> mutation, CancellationToken cancellationToken = default)
    {
        var deleted = false;
        await RunGatedAsync(async changes =>
        {
            await _topology.EnsureAsync(cancellationToken);
            deleted = await mutation();
            if (deleted)
                await RemoveProductMembersAsync(productId, changes);
        }, cancellationToken);
        if (!deleted)
            return false;

        await EndCallsAsync(productId);
        await _intents.PublishAsync(new RealtimeEnvelope(RealtimeEnvelope.CurrentVersion, InstanceId,
            RealtimeEnvelopeKinds.RevokeDeletedProduct, ProductId: productId));
        return true;
    }

    public async Task RevokeChatAsync(int groupId, int userId, Func<Task> mutation, CancellationToken cancellationToken = default)
    {
        await RunGatedAsync(async changes =>
        {
            await _topology.EnsureAsync(cancellationToken);
            await mutation();
            await RemoveMembershipsAsync(userId, scope => scope.ChatGroupId == groupId, changes);
        }, cancellationToken);
        await _intents.PublishAsync(new RealtimeEnvelope(RealtimeEnvelope.CurrentVersion, InstanceId,
            RealtimeEnvelopeKinds.RevokeChat, ChatGroupId: groupId, UserId: userId));
    }

    // Called after a session was revoked in SQL on this instance. Peers drop their cached "active"
    // decision and close that session's sockets instead of waiting for the next send or token expiry.
    public Task PublishSessionRevokedAsync(int userId, Guid sessionId, CancellationToken cancellationToken = default)
        => _intents.PublishAsync(new RealtimeEnvelope(RealtimeEnvelope.CurrentVersion, InstanceId,
            RealtimeEnvelopeKinds.RevokeSession, UserId: userId, SessionId: sessionId), cancellationToken);

    // Caller owns _gate.
    private async Task RevokeProductLocallyAsync(int productId, int userId, List<PresenceChange> changes)
    {
        await RemoveMembershipsAsync(userId, scope => scope.ProductId == productId, changes);
        foreach (var entry in _connections.Values.Where(entry => entry.UserId == userId))
            await AnnounceAccessChangeAsync(entry, productId);
    }

    // Caller owns _gate.
    private async Task RemoveProductMembersAsync(int productId, List<PresenceChange> changes)
    {
        var userIds = _connections.Values
            .Where(entry => entry.Groups.Values.Any(scope => scope.ProductId == productId))
            .Select(entry => entry.UserId)
            .Distinct()
            .ToArray();
        foreach (var userId in userIds)
            await RevokeProductLocallyAsync(productId, userId, changes);
    }

    private async Task AnnounceAccessChangeAsync(Entry entry, int productId)
    {
        try
        {
            await base.SendConnectionAsync(entry.ConnectionId, "DashboardAccessChanged",
                new object?[] { new { ProductId = productId } }, CancellationToken.None);
        }
        catch
        {
            entry.Connection.Abort();
        }
    }

    // Must run outside the gate: ending a call sends messages, and every send takes the gate.
    private Task EndCallsAsync(int productId)
        => _services.GetService<CallRegistry>()?.EndProductAsync(productId) ?? Task.CompletedTask;

    // Caller owns _gate.
    private async Task RemoveMembershipsAsync(int userId, Func<RealtimeGroupScope, bool> match, List<PresenceChange> changes)
    {
        foreach (var entry in _connections.Values.Where(entry => entry.UserId == userId))
        {
            foreach (var (group, scope) in entry.Groups.Where(membership => match(membership.Value)).ToArray())
                await RemoveMembershipAsync(entry, group, scope, changes);
        }
    }

    // Caller owns _gate.
    private async Task RemoveMembershipAsync(Entry entry, string group, RealtimeGroupScope scope, List<PresenceChange> changes)
    {
        entry.Groups.Remove(group);
        // Once SQL committed, cancellation of the caller must not skip cleanup.
        try
        {
            await base.RemoveFromGroupAsync(entry.ConnectionId, group, CancellationToken.None);
        }
        catch
        {
            entry.Connection.Abort();
        }
        LeaveChat(entry, scope, changes);
    }

    private void LeaveChat(Entry entry, RealtimeGroupScope scope, List<PresenceChange> changes)
    {
        if (scope.ChatGroupId is { } chatGroupId && _presence.Leave(entry.ConnectionId, chatGroupId) is { } change)
            changes.Add(change);
    }

    private async Task RevokeSessionLocallyAsync(int userId, Guid sessionId, CancellationToken cancellationToken)
    {
        _sessions.EvictCachedSession(userId, sessionId);
        await RunGatedAsync(_ =>
        {
            foreach (var entry in _connections.Values.Where(entry => entry.UserId == userId))
            {
                if (Guid.TryParse(entry.Connection.User?.FindFirstValue("sid"), out var entrySessionId) && entrySessionId == sessionId)
                    entry.Connection.Abort();
            }
            return Task.CompletedTask;
        }, cancellationToken);
    }

    // ---- Sending ------------------------------------------------------------------------------

    public override Task SendGroupAsync(string groupName, string methodName, object?[] args, CancellationToken cancellationToken = default)
        => SendToGroupsAsync([groupName], new RealtimeMessage(methodName, args), null, cancellationToken);

    public override Task SendGroupExceptAsync(string groupName, string methodName, object?[] args, IReadOnlyList<string> excludedConnectionIds, CancellationToken cancellationToken = default)
        => SendToGroupsAsync([groupName], new RealtimeMessage(methodName, args), excludedConnectionIds, cancellationToken);

    public override Task SendGroupsAsync(IReadOnlyList<string> groupNames, string methodName, object?[] args, CancellationToken cancellationToken = default)
        => SendToGroupsAsync(groupNames.Distinct().ToArray(), new RealtimeMessage(methodName, args), null, cancellationToken);

    // Call owner/signalling messages use direct connection targets, not just groups.
    public override Task SendConnectionAsync(string connectionId, string methodName, object?[] args, CancellationToken cancellationToken = default)
        => SendToConnectionsAsync([connectionId], new RealtimeMessage(methodName, args), cancellationToken);

    public override Task SendConnectionsAsync(IReadOnlyList<string> connectionIds, string methodName, object?[] args, CancellationToken cancellationToken = default)
        => SendToConnectionsAsync(connectionIds.Distinct().ToArray(), new RealtimeMessage(methodName, args), cancellationToken);

    public override Task SendUserAsync(string userId, string methodName, object?[] args, CancellationToken cancellationToken = default)
        => SendToUsersAsync([userId], new RealtimeMessage(methodName, args), cancellationToken);

    public override Task SendUsersAsync(IReadOnlyList<string> userIds, string methodName, object?[] args, CancellationToken cancellationToken = default)
        => SendToUsersAsync(userIds.Distinct().ToArray(), new RealtimeMessage(methodName, args), cancellationToken);

    public override Task SendAllAsync(string methodName, object?[] args, CancellationToken cancellationToken = default)
        => SendToAllAsync(new RealtimeMessage(methodName, args), null, cancellationToken);

    public override Task SendAllExceptAsync(string methodName, object?[] args, IReadOnlyList<string> excludedConnectionIds, CancellationToken cancellationToken = default)
        => SendToAllAsync(new RealtimeMessage(methodName, args), excludedConnectionIds, cancellationToken);

    private async Task SendToGroupsAsync(string[] groups, RealtimeMessage message, IReadOnlyList<string>? except, CancellationToken cancellationToken)
    {
        foreach (var group in groups)
            await DeliverToGroupAsync(group, message, except, cancellationToken);
        await _intents.PublishSendAsync(RealtimeEnvelopeKinds.Group, groups, except, message, cancellationToken);
    }

    private async Task SendToConnectionsAsync(string[] connectionIds, RealtimeMessage message, CancellationToken cancellationToken)
    {
        foreach (var connectionId in connectionIds)
            await DeliverToConnectionAsync(connectionId, message, cancellationToken);
        // Connection ids are unique across instances; peers that do not own it ignore the intent.
        await _intents.PublishSendAsync(RealtimeEnvelopeKinds.Connection, connectionIds, null, message, cancellationToken);
    }

    private async Task SendToUsersAsync(string[] userIds, RealtimeMessage message, CancellationToken cancellationToken)
    {
        foreach (var userId in userIds)
            await DeliverToUserAsync(userId, message, cancellationToken);
        await _intents.PublishSendAsync(RealtimeEnvelopeKinds.User, userIds, null, message, cancellationToken);
    }

    private async Task SendToAllAsync(RealtimeMessage message, IReadOnlyList<string>? except, CancellationToken cancellationToken)
    {
        await DeliverToAllAsync(message, except, cancellationToken);
        await _intents.PublishSendAsync(RealtimeEnvelopeKinds.All, null, except, message, cancellationToken);
    }

    // ---- Protected local delivery -------------------------------------------------------------

    private Task DeliverToGroupAsync(string group, RealtimeMessage message, IReadOnlyList<string>? except, CancellationToken cancellationToken)
        => RunGatedAsync(async changes =>
        {
            await _topology.EnsureAsync(cancellationToken);
            var eligible = new List<Entry>();
            foreach (var entry in _connections.Values.Where(entry => entry.Groups.ContainsKey(group)))
            {
                // Also fail closed for DB/admin changes outside the two application mutations.
                var scope = await _authorization.AuthorizeAsync(group, entry.UserId, cancellationToken);
                if (!await CanUseSessionAsync(entry, cancellationToken) || scope == null
                    || (message.Payload is CallView call && !await CanAccessChatAsync(call.GroupId, entry, cancellationToken)))
                {
                    await RemoveMembershipAsync(entry, group, entry.Groups[group], changes);
                    continue;
                }
                if (message.Product is { } product && scope.ProductId != product)
                    throw new InvalidOperationException("Product payload does not match the destination scope.");
                if ((except == null || !except.Contains(entry.ConnectionId))
                    && await _authorization.CanReceiveAsync(message.Method, message.WithFileEvent(scope), entry.UserId, cancellationToken))
                    eligible.Add(entry);
            }
            using var bounded = BoundedSend(cancellationToken);
            // Per-recipient module eligibility can differ inside the same product group.
            foreach (var entry in eligible)
                await base.SendConnectionAsync(entry.ConnectionId, message.Method, message.Wire, bounded.Token);
        }, cancellationToken);

    private async Task DeliverToConnectionAsync(string connectionId, RealtimeMessage message, CancellationToken cancellationToken)
    {
        await PruneSessionsAsync(cancellationToken);
        if (message.Payload is CallView or CallSignal)
            await RunGatedAsync(_ => DeliverCallAsync(connectionId, message, cancellationToken), cancellationToken);
        else
            await RunGatedAsync(async _ =>
            {
                if (_connections.TryGetValue(connectionId, out var recipient))
                    await DeliverIfAllowedAsync(recipient.UserId, message,
                        token => base.SendConnectionAsync(connectionId, message.Method, message.Wire, token), cancellationToken);
            }, cancellationToken);
    }

    // Caller owns _gate.
    private async Task DeliverCallAsync(string connectionId, RealtimeMessage message, CancellationToken cancellationToken)
    {
        await _topology.EnsureAsync(cancellationToken);
        if (!_connections.TryGetValue(connectionId, out var entry) || CallChatGroup(message, entry.UserId) is not { } chatGroupId)
            return;
        if (!await CanUseSessionAsync(entry, cancellationToken) || !await CanAccessChatAsync(chatGroupId, entry, cancellationToken))
            return;
        using var bounded = BoundedSend(cancellationToken);
        await base.SendConnectionAsync(connectionId, message.Method, message.Wire, bounded.Token);
    }

    /// <summary>The conversation a call message belongs to; null when the user is not in that call (any more).</summary>
    private int? CallChatGroup(RealtimeMessage message, int userId)
    {
        if (message.Payload is CallView view)
            return view.GroupId;
        try
        {
            var signal = (CallSignal)message.Payload!;
            return _services.GetRequiredService<CallRegistry>().Conversation(signal.CallId, userId).GroupId;
        }
        catch (HubException)
        {
            return null;
        }
    }

    private async Task DeliverToUserAsync(string userId, RealtimeMessage message, CancellationToken cancellationToken)
    {
        await PruneSessionsAsync(cancellationToken);
        await RunGatedAsync(async _ =>
        {
            if (int.TryParse(userId, out var id))
                await DeliverIfAllowedAsync(id, message,
                    token => base.SendUserAsync(userId, message.Method, message.Wire, token), cancellationToken);
        }, cancellationToken);
    }

    private async Task DeliverToAllAsync(RealtimeMessage message, IReadOnlyList<string>? except, CancellationToken cancellationToken)
    {
        if (message.Product is { } product)
        {
            await DeliverToGroupAsync(SignalRGroupNames.Product(product), message, except, cancellationToken);
            return;
        }
        if (message.RequiresProduct)
            throw new InvalidOperationException("Task broadcasts require an explicit product scope.");
        await PruneSessionsAsync(cancellationToken);
        if (except == null)
            await base.SendAllAsync(message.Method, message.Wire, cancellationToken);
        else
            await base.SendAllExceptAsync(message.Method, message.Wire, except, cancellationToken);
    }

    // Caller owns _gate, the same ordering used by product revocation.
    private async Task DeliverIfAllowedAsync(int userId, RealtimeMessage message, Func<CancellationToken, Task> enqueue, CancellationToken cancellationToken)
    {
        if (!await CanReceiveDirectlyAsync(userId, message, cancellationToken))
            return;
        if (message.Method == "ReceiveNotification")
            await EnqueueNotificationAsync(userId, message, enqueue, cancellationToken);
        else
            await enqueue(cancellationToken);
    }

    // Direct product-scoped invalidations must not bypass group authorization.
    // Personal notifications and availability carry separate, producer-owned contracts.
    private async Task<bool> CanReceiveDirectlyAsync(int userId, RealtimeMessage message, CancellationToken cancellationToken)
    {
        if (message.Product is not { } product)
            return !message.RequiresProduct;
        var scope = product > 0 ? await _authorization.AuthorizeAsync(SignalRGroupNames.Product(product), userId, cancellationToken) : null;
        return scope != null
            && await _authorization.CanReceiveAsync(message.Method, message.WithFileEvent(scope), userId, cancellationToken);
    }

    // Caller owns _gate. The SQL authorization locks are taken after the gate and held through the actual enqueue.
    private async Task EnqueueNotificationAsync(int userId, RealtimeMessage message, Func<CancellationToken, Task> enqueue, CancellationToken cancellationToken)
    {
        using var bounded = BoundedSend(cancellationToken);
        var token = bounded.Token;
        if (message.Payload is not NotificationDto notification)
            return;
        var product = NotificationRecipientAccess.ProductId(notification.ActionUrl);
        if (!product.HasValue)
        {
            if (!NotificationRecipientAccess.RequiresProduct(notification.Icon, notification.ActionUrl))
                await enqueue(token);
            return;
        }
        await using var connection = TaskRiteDatabase.From(_services.GetRequiredService<IConfiguration>()).CreateConnection();
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginLockingTransactionAsync(token);
        if (await NotificationRecipientAccess.AllowedAsync(connection, transaction, product.Value, userId, token)
            && await PersonalWorkNotifications.CanDeliverAsync(connection, userId, notification.Icon, notification.ActionUrl, transaction))
            await enqueue(token);
        await transaction.CommitAsync(token);
    }

    private Task<bool> CanUseSessionAsync(Entry entry, CancellationToken cancellationToken)
        => _sessions.IsActiveAsync(entry.Connection.User, cancellationToken);

    private async Task<bool> CanAccessChatAsync(int chatGroupId, Entry entry, CancellationToken cancellationToken)
        => await _authorization.AuthorizeAsync(SignalRGroupNames.Chat(chatGroupId), entry.UserId, cancellationToken) != null;

    private Task PruneSessionsAsync(CancellationToken cancellationToken)
        => RunGatedAsync(async changes =>
        {
            await _topology.EnsureAsync(cancellationToken);
            foreach (var entry in _connections.Values.ToArray())
            {
                if (await CanUseSessionAsync(entry, cancellationToken))
                    continue;
                foreach (var (group, scope) in entry.Groups.ToArray())
                    await RemoveMembershipAsync(entry, group, scope, changes);
                entry.Connection.Abort();
                _connections.Remove(entry.ConnectionId);
                await base.OnDisconnectedAsync(entry.Connection);
                if (_presence.Disconnect(entry.ConnectionId) is { } change)
                    changes.Add(change);
            }
        }, cancellationToken);

    // ---- Intents of other instances -----------------------------------------------------------

    // An instance without connections has nothing to deliver, so it subscribes on the first one.
    private void EnsureSubscribed()
    {
        if (_bus != null && Interlocked.Exchange(ref _subscribed, 1) == 0)
            _subscription = _bus.Subscribe(InstanceId, HandleRemoteAsync);
    }

    // Bus subscription callback (public for the multi-instance tests).
    public async Task HandleRemoteAsync(RealtimeEnvelope envelope)
    {
        if (envelope.Version != RealtimeEnvelope.CurrentVersion || envelope.Origin == InstanceId)
            return;
        using var timeout = new CancellationTokenSource(RemoteIntentTimeout);
        switch (envelope.Kind)
        {
            case RealtimeEnvelopeKinds.RevokeProduct when envelope is { ProductId: { } productId, UserId: { } userId }:
                await RunGatedAsync(changes => RevokeProductLocallyAsync(productId, userId, changes), timeout.Token);
                break;
            case RealtimeEnvelopeKinds.RevokeDeletedProduct when envelope is { ProductId: { } productId }:
                await RunGatedAsync(changes => RemoveProductMembersAsync(productId, changes), timeout.Token);
                await EndCallsAsync(productId);
                break;
            case RealtimeEnvelopeKinds.RevokeSession when envelope is { UserId: { } userId, SessionId: { } sessionId }:
                await RevokeSessionLocallyAsync(userId, sessionId, timeout.Token);
                break;
            case RealtimeEnvelopeKinds.PresencePreference when envelope is { UserId: { } userId, Username: { } username, Preference: { } preference, PreferenceVersion: { } version }:
                // The origin already announced the change; peers only keep their view current.
                try
                {
                    _presence.SetPreference(userId, username, preference, version);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // A newer version may know preferences that this instance does not.
                }
                break;
            case RealtimeEnvelopeKinds.RevokeChat when envelope is { ChatGroupId: { } groupId, UserId: { } userId }:
                await RunGatedAsync(changes => RemoveMembershipsAsync(userId, scope => scope.ChatGroupId == groupId, changes), timeout.Token);
                break;
            default:
                await ReplaySendAsync(envelope, timeout.Token);
                break;
        }
    }

    private async Task ReplaySendAsync(RealtimeEnvelope envelope, CancellationToken timeout)
    {
        if (envelope.Method is not { } method)
            return;
        if (RealtimeArgsCodec.Decode(envelope.ArgsJson, envelope.ArgTypes, _json) is not { } decoded)
        {
            _logger.LogWarning("Realtime intent dropped: malformed payload. Kind={Kind}", envelope.Kind);
            return;
        }
        var (wire, args) = decoded;
        var message = RealtimeMessage.FromPeer(method, args, wire, envelope.PayloadProduct);
        try
        {
            await DeliverRemoteAsync(envelope, message, timeout);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !timeout.IsCancellationRequested)
        {
            _logger.LogWarning("Realtime intent delivery failed. Kind={Kind} Method={Method} FailureType={FailureType}",
                envelope.Kind, method, FailureCode.Of(ex));
        }
    }

    private async Task DeliverRemoteAsync(RealtimeEnvelope envelope, RealtimeMessage message, CancellationToken cancellationToken)
    {
        var targets = envelope.Targets ?? [];
        switch (envelope.Kind)
        {
            case RealtimeEnvelopeKinds.Group:
                foreach (var group in targets)
                    await DeliverToGroupAsync(group, message, envelope.Except, cancellationToken);
                break;
            case RealtimeEnvelopeKinds.Connection:
                foreach (var connectionId in targets)
                {
                    if (await HasConnectionAsync(entry => entry.ConnectionId == connectionId, cancellationToken))
                        await DeliverToConnectionAsync(connectionId, message, cancellationToken);
                }
                break;
            case RealtimeEnvelopeKinds.User:
                foreach (var userId in targets)
                {
                    if (int.TryParse(userId, out var id) && await HasConnectionAsync(entry => entry.UserId == id, cancellationToken))
                        await DeliverToUserAsync(userId, message, cancellationToken);
                }
                break;
            case RealtimeEnvelopeKinds.All:
                await DeliverToAllAsync(message, envelope.Except, cancellationToken);
                break;
        }
    }

    private async Task<bool> HasConnectionAsync(Func<Entry, bool> match, CancellationToken cancellationToken)
    {
        var found = false;
        await RunGatedAsync(_ =>
        {
            found = _connections.Values.Any(match);
            return Task.CompletedTask;
        }, cancellationToken);
        return found;
    }

    // ---- Shared -------------------------------------------------------------------------------

    /// <summary>Runs one step under the gate and announces the presence changes it collected afterwards, also when it failed.</summary>
    private async Task RunGatedAsync(Func<List<PresenceChange>, Task> step, CancellationToken cancellationToken)
    {
        var changes = new List<PresenceChange>();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await step(changes);
        }
        finally
        {
            _gate.Release();
            await PublishPresenceAsync(changes);
        }
    }

    private Task PublishPresenceAsync(IReadOnlyList<PresenceChange> changes) => changes.Count == 0
        ? Task.CompletedTask
        : _services.GetRequiredService<ChatPresenceBroadcaster>().PublishAsync(changes);

    private static CancellationTokenSource BoundedSend(CancellationToken cancellationToken)
    {
        var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(SendTimeout);
        return bounded;
    }
}
