namespace TaskRite.Api.Infrastructure.Calls;

public record CallMember(int UserId, string Name, string? AvatarUrl);
public record CallConversation(int GroupId, int ProductId, int AccountId, CallMember[] Members, bool IsGroup = false);
public record CallParticipant(int UserId, Guid JoinId);
/// <summary>A finished group call: who started it, when it ran and everyone who joined at some point.</summary>
public record CallSummary(Guid CallId, int GroupId, int ProductId, int AccountId, int StartedBy, DateTimeOffset StartedAt, DateTimeOffset EndedAt, int[] Participants);
/// <summary>Records a finished group call in its conversation (a system message), once per call.</summary>
public interface ICallSummaryPublisher { Task PublishAsync(CallSummary summary, CancellationToken cancellationToken); }
public record CallView(Guid Id, int GroupId, int ProductId, int AccountId, int CallerId,
    CallMember[] Members, string State, DateTimeOffset CreatedAt, DateTimeOffset? ConnectedAt,
    bool Owned, long Version, string? EndReason = null, bool IsGroup = false, CallParticipant[]? Participants = null,
    bool InvitationDismissed = false, DateTimeOffset? InvitationExpiresAt = null);
public record CallSignal(Guid CallId, long Sequence, string Kind, string? Sdp = null,
    string? Candidate = null, string? SdpMid = null, int? SdpMLineIndex = null, bool? Sharing = null,
    int? TargetUserId = null, Guid? TargetJoinId = null, int? FromUserId = null, Guid? FromJoinId = null, bool? Muted = null);
public record TurnServer(string[] Urls, string Username, string Credential);
public record TurnCredentials(TurnServer[] IceServers, DateTimeOffset ExpiresAt);

public sealed class CallOptions
{
    public bool Enabled { get; init; }
    public string KeyId { get; init; } = "";
    public string ApiToken { get; init; } = "";
    public int TtlSeconds { get; init; } = 3600;
    public int MaxDurationSeconds { get; init; } = 3600;
    public int MaxConcurrent { get; init; } = 50;
    public int RingSeconds { get; init; } = 45;
    public static CallOptions Read(IConfiguration c) => new()
    {
        Enabled = c.GetValue<bool>("CLOUDFLARE_TURN_ENABLED"),
        KeyId = c["CLOUDFLARE_TURN_KEY_ID"] ?? "",
        ApiToken = c["CLOUDFLARE_TURN_API_TOKEN"] ?? "",
        TtlSeconds = Math.Clamp(c.GetValue("CLOUDFLARE_TURN_CREDENTIAL_TTL_SECONDS", 3600), 120, 7200),
        MaxDurationSeconds = Math.Clamp(c.GetValue("TASKRITE_CALLS_MAX_DURATION_SECONDS", 3600), 60, 7200),
        MaxConcurrent = Math.Clamp(c.GetValue("TASKRITE_CALLS_MAX_CONCURRENT", 50), 1, 500),
        RingSeconds = Math.Clamp(c.GetValue("TASKRITE_CALLS_RING_SECONDS", 45), 15, 90)
    };
}
