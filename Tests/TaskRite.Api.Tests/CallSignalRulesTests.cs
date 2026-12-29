using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Infrastructure.Calls;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CallSignalRulesTests
{
    private const string RelaySdp = "v=0\r\na=candidate:1 1 udp 1 1.2.3.4 1 typ relay\r\n";
    private const string DirectSdp = "v=0\r\na=candidate:1 1 udp 1 1.2.3.4 1 typ host\r\n";
    private const string RelayCandidate = "candidate:1 1 udp 1 1.2.3.4 1 typ relay raddr 0.0.0.0";
    private const string DirectCandidate = "candidate:1 1 udp 1 1.2.3.4 1 typ srflx";

    public static TheoryData<CallSignal, bool, string?> Signals => new()
    {
        { Signal("offer") with { Sdp = RelaySdp }, false, null },
        { Signal("answer") with { Sdp = "v=0" }, true, null },
        { Signal("offer") with { Sdp = DirectSdp }, false, "Only relay SDP is accepted." },
        { Signal("offer"), false, "Invalid call action." },
        { Signal("offer") with { Sdp = "v=0" + new string('x', 65536) }, false, "Invalid call action." },
        { Signal("ice") with { Candidate = RelayCandidate, SdpMLineIndex = 32 }, false, null },
        { Signal("ice") with { Candidate = RelayCandidate, SdpMLineIndex = 33 }, false, "Only relay ICE is accepted." },
        { Signal("ice") with { Candidate = DirectCandidate }, false, "Only relay ICE is accepted." },
        { Signal("restart"), false, null },
        { Signal("hand") with { Sharing = true }, true, null },
        { Signal("hand") with { Sharing = true }, false, "Invalid raised hand state." },
        { Signal("microphone") with { Muted = false }, false, null },
        { Signal("microphone") with { Muted = false, SdpMid = "0" }, false, "Invalid microphone state." },
        { Signal("screen") with { Sharing = false, SdpMid = "0" }, false, null },
        { Signal("camera"), false, "Invalid media state." },
        { Signal("unknown"), false, "Invalid call action." },
    };

    [Theory]
    [MemberData(nameof(Signals), DisableDiscoveryEnumeration = true)]
    public void A_signal_carries_only_what_its_kind_allows(CallSignal signal, bool isGroupCall, string? refusal)
    {
        var error = Record.Exception(() => CallSignalRules.RequireValidContent(signal, isGroupCall));
        if (refusal is null)
            Assert.Null(error);
        else
            Assert.Equal(refusal, Assert.IsType<HubException>(error).Message);
    }

    private static CallSignal Signal(string kind) => new(Guid.Empty, 1, kind);
}
