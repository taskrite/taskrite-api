using System.Text.RegularExpressions;
using static TaskRite.Api.Infrastructure.Calls.CallRules;

namespace TaskRite.Api.Infrastructure.Calls;

internal static class CallSignalKinds
{
    public const string Offer = "offer";
    public const string Answer = "answer";
    public const string Ice = "ice";
    public const string Screen = "screen";
    public const string Camera = "camera";
    public const string Microphone = "microphone";
    public const string Restart = "restart";
    public const string Hand = "hand";
}

/// <summary>What a WebRTC signal may contain, whatever the state of its call.</summary>
internal static class CallSignalRules
{
    private const int MaxSdpLength = 65536;
    private const int MaxCandidateLength = 4096;
    private const int MaxSdpMidLength = 64;

    public static void RequireValidContent(CallSignal signal, bool isGroupCall)
    {
        Require(signal.Kind is CallSignalKinds.Offer or CallSignalKinds.Answer or CallSignalKinds.Ice or CallSignalKinds.Screen
            or CallSignalKinds.Camera or CallSignalKinds.Microphone or CallSignalKinds.Restart or CallSignalKinds.Hand);
        RequireValidStatus(signal, isGroupCall);
        Require(signal.Sdp is null || signal.Sdp.Length <= MaxSdpLength);
        Require(signal.Candidate is null || signal.Candidate.Length <= MaxCandidateLength);
        Require(signal.SdpMid is null || signal.SdpMid.Length <= MaxSdpMidLength);
        if (signal.Kind is CallSignalKinds.Offer or CallSignalKinds.Answer)
            RequireRelayedDescription(signal.Sdp);
        if (signal.Kind == CallSignalKinds.Ice)
            RequireRelayedCandidate(signal);
    }

    private static void RequireValidStatus(CallSignal signal, bool isGroupCall)
    {
        var hasNoNegotiation = signal.Sdp is null && signal.Candidate is null;
        var hasNoMediaLine = signal.SdpMid is null && signal.SdpMLineIndex is null;
        switch (signal.Kind)
        {
            case CallSignalKinds.Hand:
                Require(isGroupCall && signal.Sharing.HasValue && signal.Muted is null && hasNoNegotiation && hasNoMediaLine,
                    "Invalid raised hand state.");
                break;
            case CallSignalKinds.Microphone:
                Require(signal.Muted.HasValue && signal.Sharing is null && hasNoNegotiation && hasNoMediaLine,
                    "Invalid microphone state.");
                break;
            case CallSignalKinds.Screen or CallSignalKinds.Camera:
                Require(signal.Sharing.HasValue && hasNoNegotiation, "Invalid media state.");
                break;
        }
    }

    // Only relayed candidates are allowed, so that participants never learn each other's IP address.
    private static void RequireRelayedDescription(string? sdp)
    {
        Require(!string.IsNullOrWhiteSpace(sdp) && sdp.StartsWith("v=0"));
        Require(!sdp!.Split('\n').Any(line => line.StartsWith("a=candidate:") && !line.Contains(" typ relay")),
            "Only relay SDP is accepted.");
    }

    private static void RequireRelayedCandidate(CallSignal signal)
        => Require(signal.Candidate is { Length: > 0 }
            && Regex.IsMatch(signal.Candidate, @"^candidate:\S+ \d+ (?:udp|tcp) \d+ \S+ \d+ typ relay(?: .*)?$", RegexOptions.IgnoreCase)
            && signal.SdpMLineIndex is null or >= 0 and <= 32, "Only relay ICE is accepted.");
}
