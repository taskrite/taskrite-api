using System.Text.Json;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messages.Models;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Hubs;

// Carries realtime publish intents between API instances.
// Each instance delivers an intent only to its own connections, through the same protected
// RevocableHubLifetimeManager checks it uses for local sends. Security never depends on delivery
// of a bus message: every send rechecks SQL authority per recipient on the receiving instance.
public interface IRealtimeBus
{
    // False when no other instance can receive: publishers then skip serialization entirely.
    bool HasPeers(string instanceId);
    Task PublishAsync(RealtimeEnvelope envelope, CancellationToken cancellationToken);
    IDisposable Subscribe(string instanceId, Func<RealtimeEnvelope, Task> handler);
}

public static class RealtimeEnvelopeKinds
{
    public const string Group = "group";
    public const string Connection = "connection";
    public const string User = "user";
    public const string All = "all";
    public const string RevokeProduct = "revoke-product";
    public const string RevokeDeletedProduct = "revoke-deleted-product";
    public const string RevokeChat = "revoke-chat";
    public const string RevokeSession = "revoke-session";
    public const string PresencePreference = "presence-preference";
}

// One id per API process, shared by the lifetime manager, the bus and cluster presence.
public sealed class RealtimeInstance
{
    public string Id { get; }
    public RealtimeInstance(IConfiguration configuration)
        => Id = configuration["Realtime:InstanceId"] is { Length: > 0 } configured ? configured : $"{Environment.MachineName}-{Environment.ProcessId}-{Guid.NewGuid():N}";
    public RealtimeInstance(string id) => Id = id;
}

// Which users are online on *other* instances. The in-process default knows no other instance.
public interface IClusterPresence
{
    // Records this instance's local online/offline transition carried by a presence change.
    Task MarkAsync(PresenceChange change, CancellationToken cancellationToken = default);
    Task<IReadOnlySet<int>> OnlineElsewhereAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default);
    Task PublishPreferenceAsync(int userId, string username, string preference, long version, CancellationToken cancellationToken = default);
}

public sealed class InProcessClusterPresence : IClusterPresence
{
    private static readonly IReadOnlySet<int> None = new HashSet<int>();
    public Task MarkAsync(PresenceChange change, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<IReadOnlySet<int>> OnlineElsewhereAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default) => Task.FromResult(None);
    public Task PublishPreferenceAsync(int userId, string username, string preference, long version, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

// Wire contract (v1). Must stay serializable on its own: a networked bus sends it as JSON.
public sealed record RealtimeEnvelope(
    int Version,
    string Origin,
    string Kind,
    IReadOnlyList<string>? Targets = null,
    IReadOnlyList<string>? Except = null,
    string? Method = null,
    string? ArgsJson = null,
    IReadOnlyList<string?>? ArgTypes = null,
    int? PayloadProduct = null,
    int? ProductId = null,
    int? ChatGroupId = null,
    int? UserId = null,
    Guid? SessionId = null,
    string? Username = null,
    string? Preference = null,
    long? PreferenceVersion = null)
{
    public const int CurrentVersion = 1;
}

// Arguments travel as the exact JSON the hub protocol would write, so remote clients receive the
// same bytes as local ones. Types the protected checks inspect are rehydrated for those checks only.
public static class RealtimeArgsCodec
{
    private static readonly Dictionary<string, Type> Known = new(StringComparer.Ordinal)
    {
        [nameof(CallView)] = typeof(CallView),
        [nameof(CallSignal)] = typeof(CallSignal),
        [nameof(NotificationDto)] = typeof(NotificationDto),
        [nameof(CdnRealtimeEvent)] = typeof(CdnRealtimeEvent),
    };

    public static (string Json, string?[] Types) Encode(object?[] args, JsonSerializerOptions options)
    {
        var types = args.Select(arg => arg != null && Known.TryGetValue(arg.GetType().Name, out var type) && type == arg.GetType() ? arg.GetType().Name : null).ToArray();
        return (JsonSerializer.Serialize(args, options), types);
    }

    // Wire: JsonElement per argument, written verbatim by the hub protocol.
    // Checks: the rehydrated known types, JsonElement otherwise. Null when the payload is malformed.
    public static (object?[] Wire, object?[] Checks)? Decode(string? json, IReadOnlyList<string?>? types, JsonSerializerOptions options)
    {
        try
        {
            using var document = JsonDocument.Parse(json ?? "[]");
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return null;
            var wire = document.RootElement.EnumerateArray().Select(element => (object?)element.Clone()).ToArray();
            var checks = new object?[wire.Length];
            for (var i = 0; i < wire.Length; i++)
            {
                var element = (JsonElement)wire[i]!;
                var tag = types != null && i < types.Count ? types[i] : null;
                checks[i] = element.ValueKind == JsonValueKind.Null ? null
                    : tag != null && Known.TryGetValue(tag, out var type) ? element.Deserialize(type, options) ?? throw new JsonException()
                    : element;
                if (element.ValueKind == JsonValueKind.Null)
                    wire[i] = null;
            }
            return (wire, checks);
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}

// Default bus. In one process there is normally a single lifetime manager, so it has no peers and
// publishing is free. Several managers sharing one instance (tests) behave like separate API instances.
public sealed class InProcessRealtimeBus(ILogger<InProcessRealtimeBus> logger) : IRealtimeBus
{
    private readonly object _gate = new();
    private readonly List<(string Instance, Func<RealtimeEnvelope, Task> Handler)> _subscribers = new();

    public bool HasPeers(string instanceId)
    {
        lock (_gate)
            return _subscribers.Any(s => s.Instance != instanceId);
    }

    public async Task PublishAsync(RealtimeEnvelope envelope, CancellationToken cancellationToken)
    {
        (string Instance, Func<RealtimeEnvelope, Task> Handler)[] targets;
        lock (_gate)
            targets = _subscribers.Where(s => s.Instance != envelope.Origin).ToArray();
        foreach (var target in targets)
        {
            try
            { await target.Handler(envelope); }
            catch (Exception ex) { logger.LogWarning("Realtime bus delivery failed. Kind={Kind} FailureType={FailureType}", envelope.Kind, FailureCode.Of(ex)); }
        }
    }

    public IDisposable Subscribe(string instanceId, Func<RealtimeEnvelope, Task> handler)
    {
        var entry = (instanceId, handler);
        lock (_gate)
            _subscribers.Add(entry);
        return new Unsubscriber(() => { lock (_gate) _subscribers.Remove(entry); });
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        private int _disposed;
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) dispose(); }
    }
}
