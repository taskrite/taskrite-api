using static TaskRite.Api.Infrastructure.Calls.CallRules;

namespace TaskRite.Api.Infrastructure.Calls;

/// <summary>The call states clients see in <see cref="CallView.State"/>.</summary>
internal static class CallStates
{
    public const string Ringing = "Ringing";
    public const string Connecting = "Connecting";
    public const string Connected = "Connected";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";
    public const string Missed = "Missed";
    public const string Failed = "Failed";
    public const string Ended = "Ended";
}

/// <summary>The browser tab through which a user takes part in a call.</summary>
internal sealed class CallEndpoint(string connection, string token, DateTimeOffset now)
{
    private const int MaxSignalsPerWindow = 250;
    private static readonly TimeSpan SignalWindow = TimeSpan.FromSeconds(10);

    private DateTimeOffset _signalWindowStart = now;
    private int _signalsInWindow;

    public string Connection { get; set; } = connection;
    public Guid JoinId { get; } = Guid.NewGuid();
    public string Token { get; } = token;
    public DateTimeOffset LastSeen { get; set; } = now;
    public long LastSequence { get; set; }
    public bool MediaConnected { get; set; }
    public TurnCredentials? Credentials { get; set; }
    public List<TurnCredentials> PreviousCredentials { get; } = [];
    public bool IssuingCredentials { get; set; }

    public void CountSignal(DateTimeOffset at)
    {
        if (at - _signalWindowStart >= SignalWindow)
        {
            _signalWindowStart = at;
            _signalsInWindow = 0;
        }
        Require(++_signalsInWindow <= MaxSignalsPerWindow, "Signal limit exceeded.");
    }
}

/// <summary>One direct or group call. It is not thread safe: <see cref="CallRegistry"/> guards every access with its lock.</summary>
internal sealed class CallSession(CallConversation conversation, int caller, CallEndpoint endpoint, DateTimeOffset now)
{
    /// <summary>Group call: the (lower, higher) user id pairs whose offer has no answer yet.</summary>
    private readonly HashSet<(int, int)> _pairsAwaitingAnswer = [];
    /// <summary>Direct call: the caller's offer has no answer yet.</summary>
    private bool _awaitingAnswer;

    public Guid Id { get; } = Guid.NewGuid();
    public CallConversation Conversation { get; set; } = conversation;
    public int Caller { get; } = caller;
    public string State { get; set; } = CallStates.Ringing;
    public string? EndReason { get; set; }
    public bool AvailabilityNotified { get; set; }
    public long Version { get; set; } = 1;
    public DateTimeOffset Created { get; } = now;
    public DateTimeOffset Changed { get; private set; } = now;
    public DateTimeOffset? ConnectedAt { get; set; }
    public HashSet<int> DismissedInvitations { get; } = [];
    /// <summary>When a member was last rung again by someone in the call; their invitation window restarts there.</summary>
    public Dictionary<int, DateTimeOffset> RungAgainAt { get; } = [];
    /// <summary>Everyone who joined the group call at some point, for its summary.</summary>
    public HashSet<int> Joined { get; } = [];
    public bool Summarized { get; set; }
    /// <summary>The users currently in the call, each with the one tab that owns their side.</summary>
    public Dictionary<int, CallEndpoint> Owners { get; } = new() { [caller] = endpoint };

    public bool IsGroup => Conversation.IsGroup;
    public int Callee => OtherMember(Caller);
    public bool Active => State is CallStates.Ringing or CallStates.Connecting or CallStates.Connected;
    public bool Negotiating => State is CallStates.Connecting or CallStates.Connected;

    public int OtherMember(int user) => Conversation.Members.Single(member => member.UserId != user).UserId;
    public bool HasMember(int user) => Conversation.Members.Any(member => member.UserId == user);

    /// <summary>A group call occupies only those who joined it; a direct call occupies both sides while it rings.</summary>
    public bool Occupies(int user) => IsGroup ? Owners.ContainsKey(user) : HasMember(user);

    public bool IsIn(CallConversation conversation)
        => Conversation.GroupId == conversation.GroupId
            && Conversation.ProductId == conversation.ProductId
            && Conversation.AccountId == conversation.AccountId;

    public CallEndpoint Owner(int user, string connection)
    {
        Require(Active && Owners.TryGetValue(user, out var endpoint) && endpoint.Connection == connection,
            "This call is open in another tab or has ended.");
        return Owners[user];
    }

    public void MarkChanged(DateTimeOffset at)
    {
        Version++;
        Changed = at;
    }

    public void RemoveOwner(int user)
    {
        Owners.Remove(user);
        DismissedInvitations.Add(user);
        _pairsAwaitingAnswer.RemoveWhere(pair => pair.Item1 == user || pair.Item2 == user);
    }

    /// <summary>One side offers and the other answers, in turn, so that two offers never cross.</summary>
    public void RequireNegotiationTurn(string kind, int user, int targetUser)
    {
        var isOffer = kind == CallSignalKinds.Offer;
        if (IsGroup)
        {
            var awaitingAnswer = _pairsAwaitingAnswer.Contains(Pair(user, targetUser));
            Require(isOffer ? user < targetUser && !awaitingAnswer : user > targetUser && awaitingAnswer);
        }
        else
        {
            Require(isOffer ? user == Caller && !_awaitingAnswer : user == Callee && _awaitingAnswer);
        }
    }

    public void RecordNegotiation(string kind, int user, int targetUser)
    {
        if (kind == CallSignalKinds.Offer)
        {
            if (IsGroup)
                _pairsAwaitingAnswer.Add(Pair(user, targetUser));
            else
                _awaitingAnswer = true;
        }
        else if (kind is CallSignalKinds.Answer or CallSignalKinds.Restart)
        {
            if (IsGroup)
                _pairsAwaitingAnswer.Remove(Pair(user, targetUser));
            else
                _awaitingAnswer = false;
        }
    }

    private static (int, int) Pair(int first, int second) => (Math.Min(first, second), Math.Max(first, second));
}
