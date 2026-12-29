namespace TaskRite.Api.Infrastructure.Realtime;

// Single-process connection and call state. Preferences are persisted separately in SQL.
// With several instances, other instances' users come from IClusterPresence, and revisions use a
// hybrid clock (wall-clock ms * 1000 + counter) so clients can order events from any instance.
public sealed class ChatPresenceRegistry(TimeProvider? hybridClock = null)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ConnectionEntry> _connections = new(StringComparer.Ordinal);
    private readonly Dictionary<int, HashSet<string>> _userConnections = new();
    private readonly Dictionary<int, UserState> _users = new();
    private readonly Dictionary<Guid, HashSet<int>> _connectedCalls = new();
    private long _revision;

    public long Revision { get { lock (_gate) return _revision; } }

    public long NextRevision() { lock (_gate) return Advance(); }

    private long Advance()
    {
        _revision = hybridClock == null ? _revision + 1 : Math.Max(_revision + 1, hybridClock.GetUtcNow().ToUnixTimeMilliseconds() * 1000);
        return _revision;
    }

    public PresenceChange? Join(int userId, string username, string connectionId, int groupId)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connectionId, out var entry))
                _connections[connectionId] = entry = new ConnectionEntry(userId, username);
            if (entry.UserId != userId)
                throw new InvalidOperationException("Connection owner changed.");
            if (!entry.Groups.Add(groupId))
                return null;
            if (!_userConnections.TryGetValue(userId, out var connections))
                _userConnections[userId] = connections = new HashSet<string>(StringComparer.Ordinal);
            var wasOnline = connections.Count > 0;
            connections.Add(connectionId);
            var user = GetUser(userId, username);
            return wasOnline ? null : Change(userId, user);
        }
    }

    public PresenceChange? Leave(string connectionId, int groupId)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connectionId, out var entry) || !entry.Groups.Remove(groupId))
                return null;
            if (entry.Groups.Count > 0)
                return null;
            _connections.Remove(connectionId);
            var connections = _userConnections[entry.UserId];
            connections.Remove(connectionId);
            if (connections.Count > 0)
                return null;
            _userConnections.Remove(entry.UserId);
            return Change(entry.UserId, GetUser(entry.UserId, entry.Username));
        }
    }

    public PresenceChange? Disconnect(string connectionId)
    {
        lock (_gate)
        {
            if (!_connections.Remove(connectionId, out var entry))
                return null;
            var connections = _userConnections[entry.UserId];
            connections.Remove(connectionId);
            if (connections.Count > 0)
                return null;
            _userConnections.Remove(entry.UserId);
            return Change(entry.UserId, GetUser(entry.UserId, entry.Username));
        }
    }

    public PresenceChange? SetPreference(int userId, string username, string preference, long version)
    {
        if (preference is not ("Online" or "Away" or "Busy"))
            throw new ArgumentOutOfRangeException(nameof(preference));
        lock (_gate)
        {
            var user = GetUser(userId, username);
            if (version <= user.PreferenceVersion)
                return null;
            var before = Effective(userId, user);
            user.Preference = preference;
            user.PreferenceVersion = version;
            return _userConnections.ContainsKey(userId) && Effective(userId, user) != before ? Change(userId, user) : null;
        }
    }

    public IReadOnlyList<PresenceChange> SetCallState(Guid callId, IReadOnlyCollection<int> members, bool connected)
    {
        lock (_gate)
        {
            var previous = _connectedCalls.TryGetValue(callId, out var existing) ? existing : new HashSet<int>();
            var next = connected ? members.ToHashSet() : new HashSet<int>();
            if (connected)
                _connectedCalls[callId] = next;
            else
                _connectedCalls.Remove(callId);
            var changes = new List<PresenceChange>();
            foreach (var id in previous.Union(next))
            {
                if (previous.Contains(id) == next.Contains(id) || !_userConnections.ContainsKey(id))
                    continue;
                if (!connected && _connectedCalls.Values.Any(users => users.Contains(id)))
                    continue;
                var user = GetUser(id, string.Empty);
                if (user.Username.Length > 0)
                    changes.Add(Change(id, user));
            }
            return changes;
        }
    }

    public PresenceSnapshot Snapshot(IReadOnlyCollection<(int UserId, string Username, string Preference, long Version)> users)
        => Snapshot(users, new HashSet<int>());

    // onlineElsewhere: users connected on another instance; their call state is not known here.
    public PresenceSnapshot Snapshot(IReadOnlyCollection<(int UserId, string Username, string Preference, long Version)> users, IReadOnlySet<int> onlineElsewhere)
    {
        lock (_gate)
        {
            foreach (var item in users)
            {
                var user = GetUser(item.UserId, item.Username);
                if (item.Version > user.PreferenceVersion)
                {
                    user.Preference = item.Preference;
                    user.PreferenceVersion = item.Version;
                }
            }
            return new PresenceSnapshot(_revision, users.Select(item =>
            {
                var user = _users[item.UserId];
                if (!_userConnections.ContainsKey(item.UserId) && onlineElsewhere.Contains(item.UserId))
                    return new PresenceUser(item.UserId, item.Username, true, user.Preference);
                return new PresenceUser(item.UserId, item.Username, _userConnections.ContainsKey(item.UserId), Effective(item.UserId, user));
            }).ToArray());
        }
    }

    private UserState GetUser(int userId, string username)
    {
        if (!_users.TryGetValue(userId, out var user))
            _users[userId] = user = new UserState(username);
        else if (username.Length > 0)
            user.Username = username;
        return user;
    }

    private string Effective(int userId, UserState user) => !_userConnections.ContainsKey(userId) ? "Offline" :
        _connectedCalls.Values.Any(users => users.Contains(userId)) ? "InCall" : user.Preference;

    private PresenceChange Change(int userId, UserState user)
    {
        var status = Effective(userId, user);
        return new PresenceChange(userId, user.Username, status != "Offline", Advance(), DateTimeOffset.UtcNow, status);
    }

    private sealed class ConnectionEntry(int userId, string username)
    {
        public int UserId { get; } = userId;
        public string Username { get; } = username;
        public HashSet<int> Groups { get; } = new();
    }
    private sealed class UserState(string username)
    {
        public string Username = username;
        public string Preference = "Online";
        public long PreferenceVersion;
    }
}

public sealed record PresenceChange(int UserId, string Username, bool IsOnline, long Revision, DateTimeOffset Timestamp, string Status);
public sealed record PresenceUser(int UserId, string Username, bool IsOnline, string Status);
public sealed record PresenceSnapshot(long Revision, IReadOnlyList<PresenceUser> Users);
