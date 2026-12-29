using System.Net;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Realtime;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class VoiceCallTests
{
    private const string Token = "a-private-per-tab-token-32-characters";

    private static CallConversation Conversation(int group = 7, int caller = 1, int callee = 2) => new(group, 10, 20,
        new[] { new CallMember(caller, "Alice", null), new CallMember(callee, "Bob", null) });

    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal sealed class Turn : ITurnClient
    {
        public int Generated, Revoked;
        public bool Fail;

        public Task<TurnCredentials> GenerateAsync(CancellationToken ct)
        {
            Generated++;
            if (Fail)
                throw new HubException("unavailable");
            return Task.FromResult(new TurnCredentials(
                new[] { new TurnServer(new[] { "turn:turn.cloudflare.com:3478" }, "temp", "ephemeral") },
                DateTimeOffset.UtcNow.AddHours(1)));
        }

        public Task RevokeAsync(string name, CancellationToken ct)
        {
            Revoked++;
            return Task.CompletedTask;
        }
    }

    private static (CallRegistry Calls, Clock Clock, Turn Turn) Create(int max = 10, ChatPresenceRegistry? presence = null)
    {
        var clock = new Clock();
        var turn = new Turn();
        var options = new CallOptions { Enabled = true, KeyId = "test", ApiToken = "test", MaxConcurrent = max };
        var quotaOptions = new CallQuotaOptions
        {
            AccountId = new string('a', 32),
            AnalyticsToken = "test",
            TurnOnlyAccountConfirmed = true,
            PeriodConfirmed = true,
            MaxStalenessSeconds = 100000,
            PeriodAnchorUtc = new DateTimeOffset(clock.Now.Year, clock.Now.Month, 1, 0, 0, 0, TimeSpan.Zero)
        };
        var quota = new CallQuotaPolicy(options, quotaOptions, clock);
        quota.Apply(new(quota.CurrentPeriod!, 0, 0, clock.Now));
        return (new(options, new HubContext(), turn, clock, NullLogger<CallRegistry>.Instance, quota, presence), clock, turn);
    }

    private static CallQuotaPolicy Quota(Clock clock)
    {
        var options = new CallOptions { Enabled = true, KeyId = "test", ApiToken = "test", MaxConcurrent = 10 };
        var quotaOptions = new CallQuotaOptions
        {
            AccountId = new string('a', 32),
            AnalyticsToken = "test",
            TurnOnlyAccountConfirmed = true,
            PeriodConfirmed = true,
            MaxStalenessSeconds = 100000,
            PeriodAnchorUtc = new DateTimeOffset(clock.Now.Year, clock.Now.Month, 1, 0, 0, 0, TimeSpan.Zero)
        };
        var quota = new CallQuotaPolicy(options, quotaOptions, clock);
        quota.Apply(new(quota.CurrentPeriod!, 0, 0, clock.Now));
        return quota;
    }

    private static CallConversation GroupConversation() => new(70, 10, 20,
        Enumerable.Range(1, 4).Select(id => new CallMember(id, $"Member {id}", null)).ToArray(), true);

    [Fact]
    public void GroupLateJoinLeaveAndRejoinKeepTheSameRoomUntilLastParticipantLeaves()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var first = calls.Join(group, 1, "a", Token);
        calls.Join(group, 2, "b", Token);
        calls.Join(group, 3, "c", Token);
        var fourth = calls.Join(group, 4, "d", Token);
        Assert.Equal(first.Id, fourth.Id);
        Assert.Equal(4, fourth.Participants!.Length);
        var oldJoin = fourth.Participants.Single(p => p.UserId == 2).JoinId;
        var left = calls.Act(first.Id, 2, "b", "end");
        Assert.False(left.Owned);
        Assert.Equal("Connected", left.State);
        Assert.Equal(3, left.Participants!.Length);
        var rejoined = calls.Join(group, 2, "b2", Token);
        Assert.Equal(first.Id, rejoined.Id);
        Assert.NotEqual(oldJoin, rejoined.Participants!.Single(p => p.UserId == 2).JoinId);
        calls.Act(first.Id, 1, "a", "end");
        calls.Act(first.Id, 2, "b2", "end");
        calls.Act(first.Id, 3, "c", "end");
        Assert.Equal("Connected", calls.CurrentGroup(group, "d")!.State);
        Assert.Equal("Ended", calls.Act(first.Id, 4, "d", "end").State);
        Assert.Null(calls.CurrentGroup(group, "d"));
        Assert.NotEqual(first.Id, calls.Join(group, 4, "d", Token).Id);
    }

    [Fact]
    public async Task ConcurrentGroupJoinsCreateExactlyOneRoomAndOneOwnerPerUser()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var views = await Task.WhenAll(Enumerable.Range(1, 4).Select(id => Task.Run(() => calls.Join(group, id, $"tab-{id}", Token))));
        Assert.Single(views.Select(v => v.Id).Distinct());
        Assert.Equal(1, calls.ActiveCount);
        Assert.Equal(4, calls.CurrentGroup(group, "tab-1")!.Participants!.Length);
        Assert.Throws<HubException>(() => calls.Join(group, 1, "sibling-tab", Token));
        Assert.Throws<HubException>(() => calls.Join(group, 999, "intruder", Token));
    }

    [Fact]
    public async Task GroupLeaseTimeoutAndLogoutRemoveOnlyTheAffectedParticipant()
    {
        var (calls, clock, _) = Create();
        var group = GroupConversation();
        var call = calls.Join(group, 1, "a", Token);
        calls.Join(group, 2, "b", Token);
        calls.Join(group, 3, "c", Token);
        clock.Now += TimeSpan.FromSeconds(36);
        calls.Heartbeat(call.Id, 2, "b");
        calls.Heartbeat(call.Id, 3, "c");
        await calls.SweepAsync(default);
        Assert.Equal(new[] { 2, 3 }, calls.CurrentGroup(group, "b")!.Participants!.Select(p => p.UserId).Order().ToArray());
        await calls.EndUserAsync(2);
        Assert.Single(calls.CurrentGroup(group, "c")!.Participants!);
        Assert.NotNull(calls.Join(group, 1, "a2", Token));
    }

    [Fact]
    public async Task EndingAProductClosesItsCallsAndLeavesOtherProductsAlone()
    {
        var (calls, _, turn) = Create();
        var group = GroupConversation();
        var room = calls.Join(group, 1, "a", Token);
        await calls.CredentialsAsync(room.Id, 1, "a", default);
        var otherProduct = Conversation(8, 5, 6) with { ProductId = 11 };
        var other = calls.Start(otherProduct, 5, "e", Token);

        await calls.EndProductAsync(group.ProductId);
        await calls.SweepAsync(default);

        Assert.Null(calls.CurrentGroup(group, "a"));
        Assert.Equal(1, turn.Revoked);
        Assert.Equal(1, calls.ActiveCount);
        Assert.Equal("Cancelled", calls.Act(other.Id, 5, "e", "end").State);
    }

    [Fact]
    public void GroupOnlyReservesJoinedUsersAndCannotOverlapADirectCall()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var room = calls.Join(group, 1, "a", Token);
        var direct = calls.Start(Conversation(8, 2, 5), 2, "b", Token);
        Assert.Throws<HubException>(() => calls.Join(group, 2, "b", Token));
        Assert.Throws<HubException>(() => calls.Start(Conversation(9, 1, 6), 1, "a", Token));
        calls.Act(direct.Id, 2, "b", "end");
        Assert.Equal(room.Id, calls.Join(group, 2, "b", Token).Id);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ActiveCallBlocksEverySecondDirectOrGroupCallEvenFromAnotherTab(bool firstGroup, bool secondGroup)
    {
        var (calls, _, _) = Create();
        var destination = GroupConversation() with { GroupId = 71 };
        calls.Join(destination, 3, "room-host", Token);
        if (firstGroup)
            calls.Join(GroupConversation(), 1, "first-tab", Token);
        else
        {
            var first = calls.Start(Conversation(), 1, "first-tab", Token);
            calls.Act(first.Id, 2, "callee-tab", "accept", Token);
            calls.Act(first.Id, 1, "first-tab", "connected");
            calls.Act(first.Id, 2, "callee-tab", "connected");
        }
        if (secondGroup)
            Assert.Throws<HubException>(() => calls.Join(destination, 1, "other-tab", Token));
        else
            Assert.Throws<HubException>(() => calls.Start(Conversation(72, 1, 6), 1, "other-tab", Token));
    }

    [Fact]
    public async Task SimultaneousGroupJoinAndDirectStartReserveTheUserExactlyOnce()
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var (calls, _, _) = Create();
            var group = GroupConversation();
            calls.Join(group, 3, "host-tab", Token);
            using var ready = new ManualResetEventSlim(false);
            bool Try(Action action)
            {
                ready.Wait();
                try
                {
                    action();
                    return true;
                }
                catch (HubException)
                {
                    return false;
                }
            }
            var joining = Task.Run(() => Try(() => calls.Join(group, 1, "group-tab", Token)));
            var starting = Task.Run(() => Try(() => calls.Start(Conversation(72, 1, 6), 1, "direct-tab", Token)));
            ready.Set();
            Assert.Single((await Task.WhenAll(joining, starting)).Where(success => success));
        }
    }

    [Fact]
    public async Task PageReloadCleanupReleasesOnlyTheExactOldGroupMembership()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var room = calls.Join(group, 1, "old-page", Token);
        var current = calls.Join(group, 2, "other-member", Token);
        var join = current.Participants!.Single(p => p.UserId == 1).JoinId;
        await calls.ReleaseGroupAsync(room.Id, 1, "wrong-page", join);
        await calls.ReleaseGroupAsync(room.Id, 999, "old-page", join);
        await calls.ReleaseGroupAsync(room.Id, 2, "old-page", join);
        await calls.ReleaseGroupAsync(room.Id, 1, "old-page", Guid.NewGuid());
        Assert.Equal(2, calls.CurrentGroup(group, "other-member")!.Participants!.Length);
        await calls.ReleaseGroupAsync(room.Id, 1, "old-page", join);
        Assert.Single(calls.CurrentGroup(group, "other-member")!.Participants!);
        var fresh = calls.Join(group, 1, "new-page", Token);
        Assert.Equal(room.Id, fresh.Id);
        await calls.ReleaseGroupAsync(room.Id, 1, "old-page", join);
        Assert.Equal(2, calls.CurrentGroup(group, "new-page")!.Participants!.Length);
        calls.Heartbeat(room.Id, 1, "new-page");
    }

    [Fact]
    public async Task PageCleanupCannotReleaseAResumedConnectionOrADirectCall()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var room = calls.Join(group, 1, "old-connection", Token);
        var join = room.Participants!.Single().JoinId;
        calls.Resume(room.Id, 1, "resumed-connection", Token);
        await calls.ReleaseGroupAsync(room.Id, 1, "old-connection", join);
        calls.Heartbeat(room.Id, 1, "resumed-connection");
        await calls.ReleaseGroupAsync(room.Id, 1, "resumed-connection", join);
        Assert.Null(calls.CurrentGroup(group, "resumed-connection"));
        var direct = calls.Start(Conversation(), 1, "direct", Token);
        await calls.ReleaseGroupAsync(direct.Id, 1, "direct", Guid.NewGuid());
        Assert.Equal(direct.GroupId, calls.Conversation(direct.Id, 1).GroupId);
    }

    [Fact]
    public void GroupVideoMetadataUsesTheSameOwnerAndJoinBoundariesAsAudio()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var room = calls.Join(group, 1, "a", Token);
        var joined = calls.Join(group, 2, "b", Token);
        var a = joined.Participants!.Single(p => p.UserId == 1).JoinId;
        var b = joined.Participants!.Single(p => p.UserId == 2).JoinId;
        Assert.Equal("b", calls.Signal(new(room.Id, 1, "camera", SdpMid: "2", Sharing: true, TargetUserId: 2, TargetJoinId: b, FromJoinId: a), 1, "a"));
        Assert.Equal("b", calls.Signal(new(room.Id, 2, "screen", SdpMid: "1", Sharing: true, TargetUserId: 2, TargetJoinId: b, FromJoinId: a), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(room.Id, 3, "camera", Sharing: true, TargetUserId: 2, TargetJoinId: b, FromJoinId: a), 1, "wrong-tab"));
        Assert.Throws<HubException>(() => calls.Signal(new(room.Id, 3, "screen", Sharing: true, TargetUserId: 2, TargetJoinId: Guid.NewGuid(), FromJoinId: a), 1, "a"));
    }

    [Fact]
    public void DecliningGroupInvitationKeepsTheRoomAndOtherInvitationsActive()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var room = calls.Join(group, 1, "caller", Token);
        Assert.NotNull(room.InvitationExpiresAt);
        Assert.False(calls.CurrentGroup(group, "invited", 2)!.InvitationDismissed);
        var declined = calls.Act(room.Id, 2, "invited", "reject");
        Assert.Equal("Connected", declined.State);
        Assert.True(declined.InvitationDismissed);
        Assert.Single(declined.Participants!);
        Assert.Equal(1, calls.ActiveCount);
        Assert.True(calls.CurrentGroup(group, "sibling-tab", 2)!.InvitationDismissed);
        Assert.False(calls.CurrentGroup(group, "other-member", 3)!.InvitationDismissed);
        Assert.Throws<HubException>(() => calls.Act(room.Id, 1, "caller", "reject"));
        Assert.Throws<HubException>(() => calls.Act(room.Id, 999, "outsider", "reject"));
        var joined = calls.Join(group, 2, "invited", Token, room.Id);
        Assert.Equal(room.Id, joined.Id);
        Assert.Equal(2, joined.Participants!.Length);
        calls.Act(room.Id, 2, "invited", "end");
        Assert.True(calls.CurrentGroup(group, "invited", 2)!.InvitationDismissed);
        Assert.Equal("Connected", calls.CurrentGroup(group, "caller", 1)!.State);
    }

    [Fact]
    public void AcceptingAnExpiredGroupInvitationCannotStartOrJoinAReplacementRoom()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var old = calls.Join(group, 1, "caller", Token);
        calls.Act(old.Id, 1, "caller", "end");
        Assert.Throws<HubException>(() => calls.Join(group, 2, "invited", Token, old.Id));
        Assert.Equal(0, calls.ActiveCount);
        var fresh = calls.Join(group, 1, "caller", Token);
        Assert.Throws<HubException>(() => calls.Join(group, 2, "invited", Token, old.Id));
        Assert.Single(calls.CurrentGroup(group, "caller")!.Participants!);
        Assert.NotEqual(old.Id, fresh.Id);
    }

    [Fact]
    public void DirectMicrophoneMetadataRequiresOwnerBooleanAndReplayProtection()
    {
        var (calls, _, _) = Create();
        var call = calls.Start(Conversation(), 1, "a", Token);
        calls.Act(call.Id, 2, "b", "accept", Token);
        Assert.Equal("b", calls.Signal(new(call.Id, 1, "microphone", Muted: true), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 1, "microphone", Muted: false), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "microphone", Muted: false), 1, "wrong-tab"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "microphone"), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "microphone", Sdp: "v=0", Muted: true), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "microphone", Sharing: true, Muted: true), 1, "a"));
        Assert.Equal("b", calls.Signal(new(call.Id, 2, "microphone", Muted: false), 1, "a"));
    }

    [Fact]
    public void GroupMicrophoneMetadataRequiresCurrentSenderAndTargetMemberships()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var call = calls.Join(group, 1, "a", Token);
        var joined = calls.Join(group, 2, "b", Token);
        var a = joined.Participants!.Single(p => p.UserId == 1).JoinId;
        var b = joined.Participants!.Single(p => p.UserId == 2).JoinId;
        Assert.Equal("b", calls.Signal(new(call.Id, 1, "microphone", TargetUserId: 2, TargetJoinId: b, FromJoinId: a, Muted: true), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "microphone", TargetUserId: 2, TargetJoinId: b, FromJoinId: Guid.NewGuid(), Muted: false), 1, "a"));
        calls.Act(call.Id, 2, "b", "end");
        calls.Join(group, 2, "b-new", Token);
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "microphone", TargetUserId: 2, TargetJoinId: b, FromJoinId: a, Muted: false), 1, "a"));
    }

    private sealed class Summaries : ICallSummaryPublisher
    {
        public List<CallSummary> Published { get; } = new();

        public Task PublishAsync(CallSummary summary, CancellationToken cancellationToken)
        {
            Published.Add(summary);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task EndedGroupCallIsSummarizedOnceWithEveryoneWhoJoined()
    {
        var (calls, clock, _) = Create();
        var group = GroupConversation();
        var summaries = new Summaries();
        calls = new(new CallOptions { Enabled = true, KeyId = "test", ApiToken = "test", MaxConcurrent = 10 }, new HubContext(), new Turn(), clock,
            NullLogger<CallRegistry>.Instance, Quota(clock), null, null, summaries);
        var call = calls.Join(group, 1, "a", Token);
        calls.Join(group, 2, "b", Token);
        clock.Now += TimeSpan.FromMinutes(3);
        calls.Act(call.Id, 2, "b", "end");
        await calls.NotifyAsync(call.Id);
        Assert.Empty(summaries.Published);
        calls.Join(group, 3, "c", Token);
        clock.Now += TimeSpan.FromMinutes(2);
        calls.Act(call.Id, 3, "c", "end");
        calls.Act(call.Id, 1, "a", "end");
        await calls.NotifyAsync(call.Id);
        await calls.NotifyAsync(call.Id);
        var summary = Assert.Single(summaries.Published);
        Assert.Equal(new[] { 1, 2, 3 }, summary.Participants);
        Assert.Equal(1, summary.StartedBy);
        Assert.Equal(TimeSpan.FromMinutes(5), summary.EndedAt - summary.StartedAt);
        Assert.Equal(70, summary.GroupId);

        var direct = calls.Start(Conversation(), 1, "a2", Token);
        calls.Act(direct.Id, 1, "a2", "end");
        await calls.NotifyAsync(direct.Id);
        Assert.Single(summaries.Published);
    }

    [Fact]
    public void SummaryCountsDistinctSharedTasksAndFirstFiles()
    {
        var (tasks, files) = CallSummaryWriter.SharedDuringCall(new[]
        {
            "{\"Type\":\"task\",\"Task\":{\"taskId\":482,\"referenceOnly\":true}}",
            "{\"Type\":\"task\",\"Task\":{\"taskId\":482}}",
            "{\"type\":\"task\",\"task\":{\"taskId\":7}}",
            "{\"type\":\"cdn_file\",\"file\":{\"id\":1,\"originalName\":\"sprint-notlari.pdf\"}}",
            "{\"type\":\"cdn_file\",\"file\":{\"id\":2,\"originalName\":\"sprint-notlari.pdf\"}}",
            "{\"type\":\"poll\"}", "{not json", "[1,2]",
        });
        Assert.Equal(2, tasks);
        Assert.Equal(new[] { "sprint-notlari.pdf" }, files);
    }

    [Fact]
    public void ParticipantCanRingAMemberAgainWithAFreshInvitationWindow()
    {
        var (calls, clock, _) = Create();
        var group = GroupConversation();
        var call = calls.Join(group, 1, "a", Token);
        calls.Join(group, 2, "b", Token);
        calls.Act(call.Id, 3, "c", "reject");
        var before = calls.CurrentGroup(group, "c", 3)!;
        Assert.True(before.InvitationDismissed);
        clock.Now += TimeSpan.FromSeconds(60);
        calls.Ring(call.Id, 1, "a", 3);
        var after = calls.CurrentGroup(group, "c", 3)!;
        Assert.False(after.InvitationDismissed);
        Assert.Equal(clock.Now.AddSeconds(45), after.InvitationExpiresAt);
        Assert.Equal(before.InvitationExpiresAt, calls.CurrentGroup(group, "d", 4)!.InvitationExpiresAt);
        Assert.Throws<HubException>(() => calls.Ring(call.Id, 2, "b", 3));
        clock.Now += TimeSpan.FromSeconds(15);
        calls.Ring(call.Id, 2, "b", 3);
        Assert.Throws<HubException>(() => calls.Ring(call.Id, 1, "a", 2));
        Assert.Throws<HubException>(() => calls.Ring(call.Id, 1, "a", 1));
        Assert.Throws<HubException>(() => calls.Ring(call.Id, 4, "d", 3));
        Assert.Throws<HubException>(() => calls.Ring(call.Id, 1, "wrong-tab", 4));
        Assert.Throws<HubException>(() => calls.Ring(call.Id, 1, "a", 99));
    }

    [Fact]
    public void DirectCallsCannotBeRungAgain()
    {
        var (calls, _, _) = Create();
        var call = calls.Start(Conversation(), 1, "a", Token);
        calls.Act(call.Id, 2, "b", "accept", Token);
        Assert.Throws<HubException>(() => calls.Ring(call.Id, 1, "a", 2));
    }

    [Fact]
    public void RaisedHandIsGroupOnlyMetadata()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var call = calls.Join(group, 1, "a", Token);
        var joined = calls.Join(group, 2, "b", Token);
        var a = joined.Participants!.Single(p => p.UserId == 1).JoinId;
        var b = joined.Participants!.Single(p => p.UserId == 2).JoinId;
        Assert.Equal("b", calls.Signal(new(call.Id, 1, "hand", TargetUserId: 2, TargetJoinId: b, FromJoinId: a, Sharing: true), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "hand", TargetUserId: 2, TargetJoinId: b, FromJoinId: a), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 3, "hand", TargetUserId: 2, TargetJoinId: b, FromJoinId: a, Sharing: true, Muted: true), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 4, "hand", TargetUserId: 2, TargetJoinId: b, FromJoinId: a, Sharing: true, Sdp: "v=0"), 1, "a"));

        var (direct, _, _) = Create();
        var one = direct.Start(Conversation(), 1, "a", Token);
        direct.Act(one.Id, 2, "b", "accept", Token);
        Assert.Throws<HubException>(() => direct.Signal(new(one.Id, 1, "hand", Sharing: true), 1, "a"));
    }

    [Fact]
    public void GroupSignalsAreTargetedAndOldJoinSignalsCannotReachARejoinedUser()
    {
        var (calls, _, _) = Create();
        var group = GroupConversation();
        var call = calls.Join(group, 1, "a", Token);
        calls.Join(group, 2, "b", Token);
        var view = calls.Join(group, 3, "c", Token);
        var a = view.Participants!.Single(p => p.UserId == 1).JoinId;
        var b = view.Participants!.Single(p => p.UserId == 2).JoinId;
        var c = view.Participants!.Single(p => p.UserId == 3).JoinId;
        Assert.Equal("b", calls.Signal(new(call.Id, 1, "offer", "v=0", TargetUserId: 2, TargetJoinId: b, FromJoinId: a), 1, "a"));
        Assert.Equal("c", calls.Signal(new(call.Id, 2, "offer", "v=0", TargetUserId: 3, TargetJoinId: c, FromJoinId: a), 1, "a"));
        Assert.Equal("a", calls.Signal(new(call.Id, 1, "answer", "v=0", TargetUserId: 1, TargetJoinId: a, FromJoinId: b), 2, "b"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 3, "offer", "v=0", TargetUserId: 4, TargetJoinId: b, FromJoinId: a), 1, "a"));
        calls.Act(call.Id, 2, "b", "end");
        calls.Join(group, 2, "b-new", Token);
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 3, "offer", "v=0", TargetUserId: 2, TargetJoinId: b, FromJoinId: a), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(call.Id, 2, "restart", TargetUserId: 1, TargetJoinId: a, FromJoinId: b), 2, "b-new"));
    }

    [Fact]
    public async Task GroupCredentialsRequireCurrentOwnershipAndAreRevokedOnLeave()
    {
        var (calls, _, turn) = Create();
        var group = GroupConversation();
        var call = calls.Join(group, 1, "a", Token);
        calls.Join(group, 2, "b", Token);
        await Assert.ThrowsAsync<HubException>(() => calls.CredentialsAsync(call.Id, 3, "c", default));
        await calls.CredentialsAsync(call.Id, 1, "a", default);
        calls.Act(call.Id, 1, "a", "end");
        await Assert.ThrowsAsync<HubException>(() => calls.CredentialsAsync(call.Id, 1, "a", default));
        await calls.SweepAsync(default);
        Assert.True(turn.Revoked > 0);
        Assert.Equal("Connected", calls.CurrentGroup(group, "b")!.State);
    }

    [Fact]
    public void CameraMetadataUsesExistingOwnerParticipantAndReplayBoundaries()
    {
        var (calls, _, _) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        calls.Act(c.Id, 2, "b", "accept", Token);
        Assert.Equal("b", calls.Signal(new(c.Id, 1, "camera", SdpMid: "2", Sharing: false), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 1, "camera", Sharing: true), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "camera", Sharing: true), 1, "wrong-tab"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "camera", Sharing: true), 999, "a"));
        Assert.Equal("a", calls.Signal(new(c.Id, 1, "camera", SdpMid: "2", Sharing: true), 2, "b"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "camera"), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "camera", Sdp: "v=0", Sharing: true), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "offer", "v=0"), 2, "b"));
    }

    [Fact]
    public void InvalidParticipantAndDeviceCannotControlOrResumeCall()
    {
        var (calls, _, _) = Create();
        var c = calls.Start(Conversation(), 1, "tab-a", Token);
        Assert.Throws<HubException>(() => calls.Act(c.Id, 999, "tab-a", "accept", Token));
        Assert.Throws<HubException>(() => calls.Act(c.Id, 1, "other-tab", "end"));
        Assert.Throws<HubException>(() => calls.Resume(c.Id, 1, "other-tab", "wrong-token"));
        Assert.Throws<HubException>(() => calls.Act(c.Id, 1, "tab-a", "accept", Token));
        Assert.Equal("Ringing", calls.Resume(c.Id, 1, "reconnected-a", Token).State);
        Assert.Throws<HubException>(() => calls.Heartbeat(c.Id, 1, "tab-a"));
    }

    [Fact]
    public async Task ConcurrentAcceptHasExactlyOneOwner()
    {
        var (calls, _, _) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        var successes = 0;
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(() =>
        {
            try
            {
                calls.Act(c.Id, 2, "b" + i, "accept", Token);
                Interlocked.Increment(ref successes);
            }
            catch (HubException) { }
        })));
        Assert.Equal(1, successes);
    }

    [Fact]
    public void DuplicateCallsAndGlobalCapacityAreAtomic()
    {
        var (calls, _, _) = Create(1);
        var c = calls.Start(Conversation(), 1, "a", Token);
        Assert.Throws<HubException>(() => calls.Start(Conversation(), 1, "a", Token));
        Assert.Throws<HubException>(() => calls.Start(Conversation(8, 3, 4), 3, "c", Token));
        calls.Act(c.Id, 1, "a", "end");
        Assert.NotNull(calls.Start(Conversation(8, 3, 4), 3, "c", Token));
    }

    [Fact]
    public void StartRateLimitCountsRepeatedAttempts()
    {
        var (calls, _, _) = Create();
        for (var i = 0; i < 5; i++)
        {
            var c = calls.Start(Conversation(), 1, "a", Token);
            calls.Act(c.Id, 1, "a", "end");
        }
        Assert.Throws<HubException>(() => calls.Start(Conversation(), 1, "a", Token));
    }

    [Fact]
    public async Task InvalidSignalingStateReplayAndNonRelayCandidatesAreRejected()
    {
        var (calls, _, _) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 1, "offer", "v=0"), 1, "a"));
        calls.Act(c.Id, 2, "b", "accept", Token);
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 1, "answer", "v=0"), 2, "b"));
        Assert.Equal("b", calls.Signal(new(c.Id, 1, "offer", "v=0"), 1, "a"));
        Assert.Equal("a", calls.Signal(new(c.Id, 1, "answer", "v=0"), 2, "b"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 1, "offer", "v=0"), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "ice", Candidate: "candidate:1 1 udp 1 127.0.0.1 123 typ host"), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "offer", "v=0\na=candidate:1 1 udp 1 127.0.0.1 123 typ host"), 1, "a"));
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "unknown"), 1, "a"));
        calls.Act(c.Id, 1, "a", "end");
        await Assert.ThrowsAsync<HubException>(() => calls.CredentialsAsync(c.Id, 1, "a", default));
    }

    [Fact]
    public async Task CredentialAccessIsOwnedCachedAndRevokedAfterEnd()
    {
        var (calls, clock, turn) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        await Assert.ThrowsAsync<HubException>(() => calls.CredentialsAsync(c.Id, 1, "a", default));
        calls.Act(c.Id, 2, "b", "accept", Token);
        await Assert.ThrowsAsync<HubException>(() => calls.CredentialsAsync(c.Id, 1, "other-tab", default));
        await Assert.ThrowsAsync<HubException>(() => calls.CredentialsAsync(c.Id, 999, "a", default));
        await calls.CredentialsAsync(c.Id, 1, "a", default);
        await calls.CredentialsAsync(c.Id, 1, "a", default);
        Assert.Equal(1, turn.Generated);
        clock.Now = clock.Now.AddHours(1);
        await calls.CredentialsAsync(c.Id, 1, "a", default);
        Assert.Equal(2, turn.Generated);
        calls.Act(c.Id, 1, "a", "end");
        await calls.SweepAsync(default);
        Assert.True(turn.Revoked > 0);
    }

    [Fact]
    public async Task ProviderFailureDoesNotPoisonCredentialRetry()
    {
        var (calls, _, turn) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        calls.Act(c.Id, 2, "b", "accept", Token);
        turn.Fail = true;
        await Assert.ThrowsAsync<HubException>(() => calls.CredentialsAsync(c.Id, 1, "a", default));
        turn.Fail = false;
        Assert.NotNull(await calls.CredentialsAsync(c.Id, 1, "a", default));
    }

    [Fact]
    public async Task RingAndLeaseTimeoutReleaseReservations()
    {
        var (calls, clock, _) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        clock.Now = clock.Now.AddSeconds(50);
        await calls.SweepAsync(default);
        Assert.Throws<HubException>(() => calls.Conversation(c.Id, 1));
        Assert.NotNull(calls.Start(Conversation(), 1, "a", Token));
    }

    [Fact]
    public async Task BothParticipantsMustReportConnectedAndDurationIsBounded()
    {
        var (calls, clock, _) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        calls.Act(c.Id, 2, "b", "accept", Token);
        Assert.Equal("Connecting", calls.Act(c.Id, 1, "a", "connected").State);
        Assert.Equal("Connected", calls.Act(c.Id, 2, "b", "connected").State);
        clock.Now = clock.Now.AddSeconds(3601);
        calls.Heartbeat(c.Id, 1, "a");
        calls.Heartbeat(c.Id, 2, "b");
        await calls.SweepAsync(default);
        Assert.Throws<HubException>(() => calls.Conversation(c.Id, 1));
    }

    [Fact]
    public async Task OnlyConnectedCallOverridesAvailabilityAndTimeoutRestoresPreference()
    {
        var presence = new ChatPresenceRegistry();
        presence.SetPreference(1, "alice", "Busy", 1);
        presence.Join(1, "alice", "a", 7);
        presence.Join(2, "bob", "b", 7);
        var (calls, clock, _) = Create(presence: presence);
        var call = calls.Start(Conversation(), 1, "a", Token);
        await calls.NotifyAsync(call.Id);
        Assert.Equal("Busy", presence.Snapshot([(1, "alice", "Busy", 1)]).Users.Single().Status);
        calls.Act(call.Id, 2, "b", "accept", Token);
        await calls.NotifyAsync(call.Id);
        calls.Act(call.Id, 1, "a", "connected");
        await calls.NotifyAsync(call.Id);
        Assert.Equal("Busy", presence.Snapshot([(1, "alice", "Busy", 1)]).Users.Single().Status);
        calls.Act(call.Id, 2, "b", "connected");
        await calls.NotifyAsync(call.Id);
        Assert.Equal("InCall", presence.Snapshot([(1, "alice", "Busy", 1)]).Users.Single().Status);
        clock.Now += TimeSpan.FromSeconds(36);
        await calls.SweepAsync(default);
        Assert.Equal("Busy", presence.Snapshot([(1, "alice", "Busy", 1)]).Users.Single().Status);
    }

    [Fact]
    public void RestartRequestAllowsRecoveryFromLostAnswerWithoutReplay()
    {
        var (calls, _, _) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        calls.Act(c.Id, 2, "b", "accept", Token);
        calls.Signal(new(c.Id, 1, "offer", "v=0"), 1, "a");
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 2, "offer", "v=0"), 1, "a"));
        Assert.Equal("a", calls.Signal(new(c.Id, 1, "restart"), 2, "b"));
        Assert.Equal("b", calls.Signal(new(c.Id, 2, "offer", "v=0"), 1, "a"));
        Assert.Equal("a", calls.Signal(new(c.Id, 2, "answer", "v=0"), 2, "b"));
    }

    [Fact]
    public void SignalFloodIsBoundedPerOwningParticipant()
    {
        var (calls, _, _) = Create();
        var c = calls.Start(Conversation(), 1, "a", Token);
        calls.Act(c.Id, 2, "b", "accept", Token);
        for (var i = 1; i <= 250; i++)
            calls.Signal(new(c.Id, i, "screen", Sharing: true), 1, "a");
        Assert.Throws<HubException>(() => calls.Signal(new(c.Id, 251, "screen", Sharing: true), 1, "a"));
    }

    [Theory]
    [InlineData("turn:turn.cloudflare.com:3478?transport=udp", true)]
    [InlineData("turns:turn.cloudflare.com:5349?transport=tcp", true)]
    [InlineData("stun:stun.cloudflare.com:3478", false)]
    [InlineData("turn:turn.cloudflare.com.evil.test", false)]
    [InlineData("turn:127.0.0.1:3478", false)]
    public void OnlyCloudflareRelayUrisAreAccepted(string uri, bool expected)
        => Assert.Equal(expected, CloudflareTurnClient.IsCloudflareRelay(uri));

    private sealed class Handler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Theory]
    [InlineData(500, "{}")]
    [InlineData(200, "{}")]
    [InlineData(200, "{\"iceServers\":[{\"urls\":[\"stun:stun.cloudflare.com\"]}]}")]
    public async Task CloudflareFailuresNeverReturnFallbackOrProviderDetails(int code, string json)
    {
        var client = new CloudflareTurnClient(new Factory(new Handler((HttpStatusCode)code, json)),
            new() { Enabled = true, KeyId = "private-key", ApiToken = "private-token" }, NullLogger<CloudflareTurnClient>.Instance);
        var error = await Assert.ThrowsAsync<HubException>(() => client.GenerateAsync(default));
        Assert.DoesNotContain("private", error.Message);
    }

    internal sealed class HubContext : IHubContext<GeneralHub>, IRealtimeNotifier
    {
        public IHubClients Clients { get; } = new HubClients();
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class HubClients : IHubClients
    {
        private readonly IClientProxy proxy = new Proxy();
        public IClientProxy All => proxy;
        public IClientProxy AllExcept(IReadOnlyList<string> ids) => proxy;
        public IClientProxy Client(string id) => proxy;
        public IClientProxy Clients(IReadOnlyList<string> ids) => proxy;
        public IClientProxy Group(string name) => proxy;
        public IClientProxy GroupExcept(string name, IReadOnlyList<string> ids) => proxy;
        public IClientProxy Groups(IReadOnlyList<string> names) => proxy;
        public IClientProxy User(string id) => proxy;
        public IClientProxy Users(IReadOnlyList<string> ids) => proxy;
    }

    private sealed class Proxy : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default) => Task.CompletedTask;
    }
}
