using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Infrastructure.Realtime;
using static TaskRite.Api.Infrastructure.Calls.CallRules;

namespace TaskRite.Api.Infrastructure.Calls;

// Deliberately single-instance. The lock makes accept, user reservations, sequences and limits atomic.
public sealed partial class CallRegistry(
    CallOptions options,
    IRealtimeNotifier hub,
    ITurnClient turn,
    TimeProvider clock,
    ILogger<CallRegistry> logger,
    CallQuotaPolicy quota,
    ChatPresenceRegistry? presence = null,
    IPresenceBroadcaster? presenceBroadcaster = null,
    ICallSummaryPublisher? summaries = null)
{
    private const string GroupCallStateEvent = "GroupCallState";
    private const string DirectCallStateEvent = "CallState";
    private const int MinTokenLength = 32;
    private const int MaxTokenLength = 128;
    private const int MaxStartsPerMinute = 5;
    private const long MaxSequenceGap = 10000;
    private const int MaxParallelRevocations = 8;
    private const int ConnectingSeconds = 60;
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(35);
    private static readonly TimeSpan RingAgainInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CredentialRenewalMargin = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StartWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan EndedSessionRetention = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RevocationBudget = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, CallSession> _sessions = [];
    private readonly Dictionary<int, Queue<DateTimeOffset>> _recentStarts = [];
    private readonly Queue<string> _pendingRevocations = new();
    private long _publishedAvailabilityVersion;

    public bool Enabled => quota.Availability.Enabled;
    public CallAvailability Availability => quota.Availability;
    public int ActiveCount { get { lock (_gate) return _sessions.Values.Count(session => session.Active); } }
    private DateTimeOffset Now => clock.GetUtcNow();

    public static string Group(int account, int product, int user) => $"calls:{account}:{product}:{user}";

    /// <summary>A participant rings a member who has not joined (again): their invitation shows for a fresh ring window.</summary>
    public CallView Ring(Guid id, int user, string connection, int target)
    {
        lock (_gate)
        {
            quota.RequireAvailable();
            var session = Find(id, user);
            Require(session.IsGroup, "People can only be called again in a group call.");
            session.Owner(user, connection);
            Require(target != user && session.HasMember(target) && !session.Owners.ContainsKey(target), "This person cannot be called.");
            Require(!session.RungAgainAt.TryGetValue(target, out var last) || Now - last >= RingAgainInterval, "This person was called a moment ago.");
            session.RungAgainAt[target] = Now;
            session.DismissedInvitations.Remove(target);
            session.MarkChanged(Now);
            return View(session, connection, user);
        }
    }

    public CallView? CurrentGroup(CallConversation conversation, string connection, int? user = null)
    {
        lock (_gate)
        {
            var session = ActiveGroupCall(conversation);
            return session is null ? null : View(session, connection, user) with { Members = conversation.Members };
        }
    }

    public CallView Join(CallConversation conversation, int user, string connection, string token, Guid? expectedCallId = null)
    {
        lock (_gate)
        {
            quota.RequireAvailable();
            Require(conversation.IsGroup && conversation.Members.Any(member => member.UserId == user));
            Require(IsValidToken(token));
            var session = ActiveGroupCall(conversation);
            if (expectedCallId.HasValue)
                Require(session?.Id == expectedCallId.Value, "The group call has ended.");
            if (session is null)
                return Start(conversation, user, connection, token);
            if (session.Owners.TryGetValue(user, out var existing))
            {
                Require(existing.Connection == connection && existing.Token == token, "The call is open in another tab.");
                return View(session, connection);
            }
            Require(!IsBusy(user), "You are in another call.");
            session.Conversation = conversation;
            session.Owners.Add(user, new CallEndpoint(connection, token, Now));
            session.Joined.Add(user);
            session.DismissedInvitations.Add(user);
            session.MarkChanged(Now);
            return View(session, connection, user);
        }
    }

    public async Task ReleaseGroupAsync(Guid id, int user, string connection, Guid joinId)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var session) || !session.Active || !session.IsGroup)
                return;
            if (!session.Owners.TryGetValue(user, out var endpoint) || endpoint.Connection != connection || endpoint.JoinId != joinId)
                return;
            Leave(session, user);
        }
        await NotifyAsync(id);
    }

    public CallConversation Conversation(Guid id, int user)
    {
        lock (_gate)
        {
            var session = Find(id, user);
            Require(session.Active);
            return session.Conversation;
        }
    }

    public CallView Start(CallConversation conversation, int user, string connection, string token)
    {
        lock (_gate)
        {
            quota.RequireAvailable();
            RequireValidConversation(conversation, user);
            Require(IsValidToken(token));
            CountStart(user);
            Require(_sessions.Values.Count(other => other.Active) < options.MaxConcurrent, "Call capacity is full.");
            var busy = conversation.IsGroup ? IsBusy(user) : conversation.Members.Any(member => IsBusy(member.UserId));
            Require(!busy, "One of the participants is in another call.");

            var session = new CallSession(conversation, user, new CallEndpoint(connection, token, Now), Now);
            if (conversation.IsGroup)
            {
                Require(!_sessions.Values.Any(other => other.Active && other.IsIn(conversation)));
                session.State = CallStates.Connected;
                session.ConnectedAt = Now;
                session.DismissedInvitations.Add(user);
                session.Joined.Add(user);
            }
            _sessions.Add(session.Id, session);
            return View(session, connection);
        }
    }

    public CallView Act(Guid id, int user, string connection, string action, string? token = null)
    {
        lock (_gate)
        {
            var session = Find(id, user);
            Require(session.Active);
            // A call can always be left, also after calling was switched off.
            if (action is not ("end" or "fail" or "reject"))
                quota.RequireAvailable();
            if (session.IsGroup)
            {
                ActInGroupCall(session, user, connection, action);
                return View(session, connection, user);
            }
            ActInDirectCall(session, user, connection, action, token);
            session.MarkChanged(Now);
            if (!session.Active)
                RevokeAllCredentials(session);
            logger.LogInformation("Call lifecycle changed. CallId={CallId}, State={State}", session.Id, session.State);
            return View(session, connection);
        }
    }

    public CallView Resume(Guid id, int user, string connection, string token)
    {
        lock (_gate)
        {
            quota.RequireAvailable();
            var session = Find(id, user);
            Require(session.Active && session.Owners.ContainsKey(user));
            var endpoint = session.Owners[user];
            Require(token.Length <= MaxTokenLength
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(endpoint.Token), Encoding.UTF8.GetBytes(token)));
            endpoint.Connection = connection;
            endpoint.LastSeen = Now;
            session.Version++;
            return View(session, connection);
        }
    }

    public void Heartbeat(Guid id, int user, string connection)
    {
        lock (_gate)
        {
            quota.RequireAvailable();
            Find(id, user).Owner(user, connection).LastSeen = Now;
        }
    }

    /// <summary>Checks a signal and returns the connection it must be relayed to.</summary>
    public string Signal(CallSignal signal, int user, string connection)
    {
        lock (_gate)
        {
            quota.RequireAvailable();
            var session = Find(signal.CallId, user);
            var sender = session.Owner(user, connection);
            var targetUser = session.IsGroup ? signal.TargetUserId ?? 0 : session.OtherMember(user);
            Require(targetUser != user && session.Owners.ContainsKey(targetUser));
            var target = session.Owners[targetUser];
            if (session.IsGroup)
                Require(signal.TargetJoinId == target.JoinId && signal.FromJoinId == sender.JoinId);
            Require(session.Negotiating);
            Require(signal.Sequence > sender.LastSequence && signal.Sequence - sender.LastSequence < MaxSequenceGap,
                "Duplicate or invalid signal.");
            CallSignalRules.RequireValidContent(signal, session.IsGroup);
            if (signal.Kind is CallSignalKinds.Offer or CallSignalKinds.Answer)
                session.RequireNegotiationTurn(signal.Kind, user, targetUser);
            sender.CountSignal(Now);

            session.RecordNegotiation(signal.Kind, user, targetUser);
            sender.LastSequence = signal.Sequence;
            return target.Connection;
        }
    }

    public async Task<TurnCredentials> CredentialsAsync(Guid id, int user, string connection, CancellationToken ct)
    {
        CallEndpoint endpoint;
        lock (_gate)
        {
            quota.RequireAvailable();
            var session = Find(id, user);
            endpoint = session.Owner(user, connection);
            Require(session.Negotiating);
            if (endpoint.Credentials is { } cached && cached.ExpiresAt > Now + CredentialRenewalMargin)
                return cached;
            Require(!endpoint.IssuingCredentials, "TURN credentials are being prepared.");
            endpoint.IssuingCredentials = true;
        }

        TurnCredentials? issued = null;
        try
        {
            issued = await turn.GenerateAsync(ct);
            lock (_gate)
            {
                // The call may have ended, or moved to another tab, while the provider answered.
                quota.RequireAvailable();
                Require(ReferenceEquals(Find(id, user).Owner(user, connection), endpoint));
                endpoint.PreviousCredentials.RemoveAll(credentials => credentials.ExpiresAt < Now);
                if (endpoint.Credentials is { } replaced)
                    endpoint.PreviousCredentials.Add(replaced);
                endpoint.Credentials = issued;
                return issued;
            }
        }
        catch
        {
            if (issued is not null)
            {
                lock (_gate)
                    QueueRevocation([issued]);
            }
            throw;
        }
        finally
        {
            lock (_gate)
                endpoint.IssuingCredentials = false;
        }
    }

    public async Task NotifyAsync(Guid id)
    {
        CallView publicView;
        Invitation[] invitations;
        string[] connections;
        IReadOnlyList<PresenceChange> presenceChanges;
        CallSummary? summary;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var session))
                return;
            publicView = View(session, null);
            summary = TakeSummary(session);
            invitations = session.Conversation.Members.Select(member => InvitationFor(session, member.UserId)).ToArray();
            connections = session.Owners.Values.Select(owner => owner.Connection).ToArray();
            var participants = session.IsGroup
                ? session.Owners.Keys.ToArray()
                : session.Conversation.Members.Select(member => member.UserId).ToArray();
            presenceChanges = presence?.SetCallState(id, participants, session.State == CallStates.Connected) ?? [];
        }

        if (presenceBroadcaster is not null && presenceChanges.Count > 0)
            await presenceBroadcaster.PublishAsync(presenceChanges);
        foreach (var invitation in invitations)
        {
            await hub.Clients.GroupExcept(invitation.Group, connections).SendAsync(StateEvent(publicView),
                publicView with { InvitationDismissed = invitation.Dismissed, InvitationExpiresAt = invitation.ExpiresAt });
        }
        foreach (var connection in connections)
            await hub.Clients.Client(connection).SendAsync(StateEvent(publicView), publicView with { Owned = true });
        if (summary is not null)
            await PublishSummaryAsync(summary);
    }

    public async Task SendPendingAsync(int accountId, int productId, int userId, string connection)
    {
        CallView[] pending;
        lock (_gate)
        {
            pending = _sessions.Values
                .Where(session => Enabled && IsInvited(session, userId)
                    && session.Conversation.AccountId == accountId && session.Conversation.ProductId == productId)
                .Select(session => View(session, null, userId))
                .ToArray();
        }
        foreach (var view in pending)
            await hub.Clients.Client(connection).SendAsync(StateEvent(view), view);
    }

    public async Task EnforceAvailabilityAsync()
    {
        Guid[] closed;
        CallAvailability availability;
        bool publish;
        lock (_gate)
        {
            availability = quota.Availability;
            publish = _publishedAvailabilityVersion != availability.Version;
            if (!availability.Enabled)
            {
                foreach (var session in _sessions.Values.Where(session => session.Active))
                {
                    session.EndReason = availability.Reason;
                    Close(session, CallStates.Ended);
                }
            }
            closed = _sessions.Values
                .Where(session => !session.Active && session.EndReason is not null && !session.AvailabilityNotified)
                .Select(session => session.Id)
                .ToArray();
        }
        if (publish)
        {
            await hub.Clients.Group("calls:availability").SendAsync("CallAvailability", availability);
            lock (_gate)
                _publishedAvailabilityVersion = availability.Version;
        }
        foreach (var id in closed)
        {
            await NotifyAsync(id);
            lock (_gate)
            {
                if (_sessions.TryGetValue(id, out var session))
                    session.AvailabilityNotified = true;
            }
        }
    }

    /// <summary>Ends calls that timed out, forgets finished ones and revokes the TURN credentials nobody needs any more.</summary>
    public async Task SweepAsync(CancellationToken ct)
    {
        var changed = new List<Guid>();
        string[] revocations;
        lock (_gate)
        {
            foreach (var session in _sessions.Values.Where(session => session.Active))
            {
                if (session.IsGroup ? ExpireGroupCall(session) : ExpireDirectCall(session))
                    changed.Add(session.Id);
            }
            ForgetFinished();
            revocations = _pendingRevocations.Distinct().ToArray();
            _pendingRevocations.Clear();
        }
        foreach (var id in changed)
            await NotifyAsync(id);
        await RevokeAsync(revocations, ct);
    }

    private static bool IsValidToken(string token) => token.Length is >= MinTokenLength and <= MaxTokenLength;

    private static string StateEvent(CallView view) => view.IsGroup ? GroupCallStateEvent : DirectCallStateEvent;

    private static void RequireValidConversation(CallConversation conversation, int user)
    {
        var userIds = conversation.Members.Select(member => member.UserId).ToArray();
        Require(conversation.GroupId > 0 && conversation.ProductId > 0 && conversation.AccountId > 0
            && (conversation.IsGroup ? userIds.Length >= 1 : userIds.Length == 2)
            && userIds.Distinct().Count() == userIds.Length
            && userIds.All(id => id > 0)
            && userIds.Contains(user));
    }

    private static bool IsInvited(CallSession session, int user) => session.IsGroup
        ? session.Active && session.HasMember(user)
        : session.State == CallStates.Ringing && session.Callee == user;

    private CallSession Find(Guid id, int user)
    {
        Require(_sessions.TryGetValue(id, out var session) && session.HasMember(user), "Call access denied.");
        return session!;
    }

    private CallSession? ActiveGroupCall(CallConversation conversation)
        => _sessions.Values.SingleOrDefault(session => session.Active && session.IsGroup && session.IsIn(conversation));

    private bool IsBusy(int user) => _sessions.Values.Any(session => session.Active && session.Occupies(user));

    private void CountStart(int user)
    {
        if (!_recentStarts.TryGetValue(user, out var starts))
            _recentStarts[user] = starts = new Queue<DateTimeOffset>();
        while (starts.TryPeek(out var startedAt) && startedAt < Now - StartWindow)
            starts.Dequeue();
        Require(starts.Count < MaxStartsPerMinute, "Too many call attempts. Wait a minute.");
        starts.Enqueue(Now);
    }

    private void ActInGroupCall(CallSession session, int user, string connection, string action)
    {
        if (action == "reject")
        {
            Require(!session.Owners.ContainsKey(user), "You can only leave a call you have joined.");
            if (session.DismissedInvitations.Add(user))
                session.Version++;
            return;
        }

        var owner = session.Owner(user, connection);
        switch (action)
        {
            case "end" or "fail":
                Leave(session, user);
                break;
            case "connected":
                owner.LastSeen = Now;
                break;
            default:
                throw new HubException("Invalid group call action.");
        }
    }

    private void ActInDirectCall(CallSession session, int user, string connection, string action, string? token)
    {
        switch (action)
        {
            case "accept":
                Require(session.State == CallStates.Ringing && session.Callee == user && token is not null && IsValidToken(token));
                session.Owners.Add(user, new CallEndpoint(connection, token!, Now));
                session.State = CallStates.Connecting;
                break;
            case "reject":
                Require(session.State == CallStates.Ringing && session.Callee == user);
                session.State = CallStates.Rejected;
                break;
            case "end" or "fail":
                session.Owner(user, connection);
                if (session.State == CallStates.Ringing)
                    session.State = CallStates.Cancelled;
                else
                    session.State = action == "fail" ? CallStates.Failed : CallStates.Ended;
                break;
            case "connected":
                var endpoint = session.Owner(user, connection);
                Require(session.Negotiating);
                endpoint.MediaConnected = true;
                endpoint.LastSeen = Now;
                if (session.Owners.Count == 2 && session.Owners.Values.All(owner => owner.MediaConnected))
                {
                    session.State = CallStates.Connected;
                    session.ConnectedAt ??= Now;
                }
                break;
            default:
                throw new HubException("Invalid call action.");
        }
    }

    private void Leave(CallSession session, int user)
    {
        if (!session.Owners.TryGetValue(user, out var endpoint))
            return;
        RevokeCredentials(endpoint);
        session.RemoveOwner(user);
        if (session.Owners.Count == 0)
            session.State = CallStates.Ended;
        session.MarkChanged(Now);
    }

    private void Close(CallSession session, string state)
    {
        session.State = state;
        session.MarkChanged(Now);
        RevokeAllCredentials(session);
    }

    private bool ExpireGroupCall(CallSession session)
    {
        var silentUsers = session.Owners.Where(owner => IsSilent(owner.Value)).Select(owner => owner.Key).ToArray();
        foreach (var user in silentUsers)
            Leave(session, user);
        if (Now - session.Created >= TimeSpan.FromSeconds(options.MaxDurationSeconds))
            Close(session, CallStates.Ended);
        return silentUsers.Length > 0 || !session.Active;
    }

    private bool ExpireDirectCall(CallSession session)
    {
        var (since, limitSeconds, expiredState) = session.State switch
        {
            CallStates.Ringing => (session.Created, options.RingSeconds, CallStates.Missed),
            CallStates.Connecting => (session.Changed, ConnectingSeconds, CallStates.Failed),
            _ => (session.ConnectedAt!.Value, options.MaxDurationSeconds, CallStates.Ended),
        };
        var longestCallSeconds = options.RingSeconds + ConnectingSeconds + options.MaxDurationSeconds;
        if (Now - since < TimeSpan.FromSeconds(limitSeconds)
            && Now - session.Created < TimeSpan.FromSeconds(longestCallSeconds)
            && !session.Owners.Values.Any(IsSilent))
            return false;
        Close(session, expiredState);
        return true;
    }

    private bool IsSilent(CallEndpoint endpoint) => Now - endpoint.LastSeen >= HeartbeatTimeout;

    private void ForgetFinished()
    {
        foreach (var (id, session) in _sessions.ToArray())
        {
            if (!session.Active && Now - session.Changed > EndedSessionRetention)
                _sessions.Remove(id);
        }
        foreach (var (user, starts) in _recentStarts.ToArray())
        {
            if (starts.All(startedAt => startedAt < Now - StartWindow))
                _recentStarts.Remove(user);
        }
    }

    private void RevokeAllCredentials(CallSession session)
    {
        foreach (var endpoint in session.Owners.Values)
            RevokeCredentials(endpoint);
    }

    private void RevokeCredentials(CallEndpoint endpoint)
    {
        QueueRevocation(endpoint.PreviousCredentials);
        if (endpoint.Credentials is { } current)
            QueueRevocation([current]);
        endpoint.Credentials = null;
        endpoint.PreviousCredentials.Clear();
    }

    private void QueueRevocation(IEnumerable<TurnCredentials> credentials)
    {
        // The sweep removes duplicates before it calls the provider.
        foreach (var server in credentials.SelectMany(item => item.IceServers))
            _pendingRevocations.Enqueue(server.Username);
    }

    private async Task RevokeAsync(string[] usernames, CancellationToken ct)
    {
        // Provider outages must not block the next session expiry sweep for minutes.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(RevocationBudget);
        try
        {
            await Parallel.ForEachAsync(
                usernames,
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelRevocations, CancellationToken = budget.Token },
                async (username, token) => await turn.RevokeAsync(username, token));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("TURN revocation budget exhausted; remaining credentials expire by TTL.");
        }
    }

    /// <summary>The summary of a group call that has just ended; null for any other call, or when it was already taken.</summary>
    private CallSummary? TakeSummary(CallSession session)
    {
        if (summaries is null || !session.IsGroup || session.Active || session.Summarized || session.Joined.Count == 0)
            return null;
        session.Summarized = true;
        var conversation = session.Conversation;
        return new CallSummary(session.Id, conversation.GroupId, conversation.ProductId, conversation.AccountId, session.Caller,
            session.ConnectedAt ?? session.Created, session.Changed, session.Joined.Order().ToArray());
    }

    private async Task PublishSummaryAsync(CallSummary summary)
    {
        // The summary is a courtesy record; a failure must never affect call state.
        try
        {
            await summaries!.PublishAsync(summary, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Group call {CallId} ended but its summary could not be recorded: {FailureType}",
                summary.CallId, exception.GetType().Name);
        }
    }

    private CallView View(CallSession session, string? connection, int? recipient = null)
    {
        var conversation = session.Conversation;
        return new CallView(session.Id, conversation.GroupId, conversation.ProductId, conversation.AccountId, session.Caller,
            conversation.Members, session.State, session.Created, session.ConnectedAt,
            Owned: session.Owners.Values.Any(owner => owner.Connection == connection),
            session.Version, session.EndReason, session.IsGroup,
            Participants: session.IsGroup
                ? session.Owners.Select(owner => new CallParticipant(owner.Key, owner.Value.JoinId)).ToArray()
                : null,
            InvitationDismissed: recipient.HasValue && session.DismissedInvitations.Contains(recipient.Value),
            InvitationExpiresAt: InvitationExpiry(session, recipient));
    }

    private Invitation InvitationFor(CallSession session, int member) => new(
        Group(session.Conversation.AccountId, session.Conversation.ProductId, member),
        session.DismissedInvitations.Contains(member),
        InvitationExpiry(session, member));

    /// <summary>Only group calls have invitations; a direct call rings until its state changes.</summary>
    private DateTimeOffset? InvitationExpiry(CallSession session, int? recipient)
    {
        if (!session.IsGroup)
            return null;
        var rungAt = recipient.HasValue && session.RungAgainAt.TryGetValue(recipient.Value, out var again) ? again : session.Created;
        return rungAt.AddSeconds(options.RingSeconds);
    }

    /// <summary>How one member's other tabs should show the call.</summary>
    private sealed record Invitation(string Group, bool Dismissed, DateTimeOffset? ExpiresAt);
}
