using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Calls;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CallQuotaTests
{
    private static readonly DateTimeOffset Anchor = DateTimeOffset.Parse("2026-10-01T00:00:00Z");

    private static CallQuotaOptions Options(bool confirmed = true) => new()
    {
        AccountId = new string('a', 32),
        AnalyticsToken = "test-analytics-only",
        TurnOnlyAccountConfirmed = true,
        PeriodConfirmed = confirmed,
        PeriodAnchorUtc = Anchor
    };

    private static (CallQuotaPolicy Policy, VoiceCallTests.Clock Clock, CallOptions Calls) Setup(CallQuotaOptions? options = null)
    {
        var clock = new VoiceCallTests.Clock { Now = Anchor.AddDays(17) };
        var calls = new CallOptions { Enabled = true, KeyId = "test", ApiToken = "test", MaxConcurrent = 50 };
        return (new(calls, options ?? Options(), clock), clock, calls);
    }

    private static void Measure(CallQuotaPolicy policy, VoiceCallTests.Clock clock, decimal gb)
        => policy.Apply(new(policy.CurrentPeriod!, gb * 1_000_000_000m, 999_000_000_000m, clock.Now));

    [Theory]
    [InlineData(0, "Available", true)]
    [InlineData(749, "Available", true)]
    [InlineData(750, "Warning", true)]
    [InlineData(850, "Warning", true)]
    [InlineData(899, "Warning", true)]
    [InlineData(900, "Blocked", false)]
    [InlineData(901, "Blocked", false)]
    [InlineData(999, "Blocked", false)]
    [InlineData(1000, "Blocked", false)]
    public void EgressThresholdsUse900CutoffAndNeverSumIngress(decimal gb, string status, bool enabled)
    {
        var (policy, clock, _) = Setup();
        Measure(policy, clock, gb);
        Assert.Equal(status, policy.Status().State);
        Assert.Equal(enabled, policy.Availability.Enabled);
        if (status == "Warning")
            Assert.Equal("Available", policy.Availability.Status);
        Assert.Equal(gb, policy.Status().TurnEgressGb);
    }

    [Fact]
    public void UnverifiedPeriodAndMissingAnalyticsNeverEnableAtStartup()
    {
        var (policy, _, _) = Setup(Options(false));
        Assert.False(policy.CanQuery);
        Assert.Equal("period_unverified", policy.Status().TelemetryError);
        Assert.Throws<HubException>(() => policy.RequireAvailable());
        var missing = Setup(new CallQuotaOptions { PeriodConfirmed = true, PeriodAnchorUtc = Anchor, TurnOnlyAccountConfirmed = true }).Policy;
        Assert.False(missing.Availability.Enabled);
        Assert.Equal("analytics_configuration_missing", missing.Status().TelemetryError);
    }

    [Fact]
    public void ShortApiFailureUsesBoundedCacheAndExpiryFailsClosed()
    {
        var (policy, clock, _) = Setup();
        Measure(policy, clock, 100);
        policy.Failure();
        clock.Now += TimeSpan.FromSeconds(599);
        Assert.True(policy.Availability.Enabled);
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.False(policy.Availability.Enabled);
        Assert.Equal("TelemetryUnavailable", policy.Availability.Status);
        Measure(policy, clock, 101);
        Assert.True(policy.Availability.Enabled);
    }

    [Fact]
    public void NearLimitRequiresFreshMeasurementWithin120Seconds()
    {
        var (policy, clock, _) = Setup();
        Measure(policy, clock, 899);
        clock.Now += TimeSpan.FromSeconds(120);
        Assert.False(policy.Availability.Enabled);
        Assert.Equal("telemetry_unavailable", policy.Availability.Reason);
    }

    [Fact]
    public void UsageHighWaterDoesNotReopenSamePeriodAfterProviderRevision()
    {
        var (policy, clock, _) = Setup();
        Measure(policy, clock, 900);
        Measure(policy, clock, 899);
        Assert.Equal("Blocked", policy.Availability.Status);
        Assert.Equal(900m, policy.Status().TurnEgressGb);
    }

    [Fact]
    public void RolloverOnlyReopensAfterFreshNewPeriodMeasurement()
    {
        var (policy, clock, _) = Setup();
        Measure(policy, clock, 900);
        clock.Now = Anchor.AddMonths(1);
        Assert.Equal("TelemetryUnavailable", policy.Availability.Status);
        Assert.Null(policy.Status().TurnEgressGb);
        Assert.Throws<InvalidOperationException>(() => policy.Apply(new(new(Anchor, Anchor.AddMonths(1)), 0, 0, clock.Now)));
        Measure(policy, clock, 0);
        Assert.True(policy.Availability.Enabled);
    }

    [Fact]
    public void UtcAnchorCanStartMidmonthAndHandles31stWithoutLocalTimeReset()
    {
        var options = new CallQuotaOptions { PeriodConfirmed = true, PeriodAnchorUtc = DateTimeOffset.Parse("2026-01-31T00:00:00Z") };
        var feb = options.PeriodAt(DateTimeOffset.Parse("2026-02-28T00:00:00Z"))!;
        Assert.Equal(DateTimeOffset.Parse("2026-02-28T00:00:00Z"), feb.Start);
        Assert.Equal(DateTimeOffset.Parse("2026-03-31T00:00:00Z"), feb.End);
    }

    [Fact]
    public void EnvironmentOptionsNeverInferOrConfirmAnUnverifiedPeriod()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TASKRITE_CALLS_QUOTA_PERIOD_ANCHOR_UTC"] = "2026-10-01T00:00:00Z"
        }).Build();
        var options = CallQuotaOptions.Read(configuration);
        Assert.Null(options.PeriodAt(Anchor.AddDays(1)));
        configuration["TASKRITE_CALLS_QUOTA_PERIOD_CONFIRMED"] = "true";
        Assert.Equal(Anchor, CallQuotaOptions.Read(configuration).PeriodAt(Anchor.AddDays(1))!.Start);
    }

    [Fact]
    public async Task StaleTelemetryClosesAnAlreadyActiveCall()
    {
        var (policy, clock, options) = Setup();
        Measure(policy, clock, 899);
        var registry = new CallRegistry(options, new VoiceCallTests.HubContext(), new VoiceCallTests.Turn(), clock, NullLogger<CallRegistry>.Instance, policy);
        registry.Start(new(7, 10, 20, new[] { new CallMember(1, "a", null), new CallMember(2, "b", null) }), 1, "a", new string('x', 32));
        clock.Now += TimeSpan.FromSeconds(120);
        await registry.EnforceAvailabilityAsync();
        Assert.Equal(0, registry.ActiveCount);
        Assert.Equal("TelemetryUnavailable", policy.Availability.Status);
    }

    [Fact]
    public void DisabledEnvironmentOverridesValidTelemetry()
    {
        var (_, clock, _) = Setup();
        var policy = new CallQuotaPolicy(new CallOptions { Enabled = false }, Options(), clock);
        Measure(policy, clock, 0);
        Assert.Equal("ManuallyDisabled", policy.Availability.Status);
        Assert.Throws<HubException>(() => policy.RequireAvailable());
    }

    [Fact]
    public async Task KillSwitchIsIdempotentClosesActiveCallsAndAllAlternatePaths()
    {
        var (policy, clock, options) = Setup();
        Measure(policy, clock, 899);
        var turn = new VoiceCallTests.Turn();
        var registry = new CallRegistry(options, new VoiceCallTests.HubContext(), turn, clock, NullLogger<CallRegistry>.Instance, policy);
        var conversation = new CallConversation(7, 10, 20, new[] { new CallMember(1, "a", null), new CallMember(2, "b", null) });
        var call = registry.Start(conversation, 1, "a", new string('x', 32));
        registry.Act(call.Id, 2, "b", "accept", new string('y', 32));
        await registry.CredentialsAsync(call.Id, 1, "a", default);
        Measure(policy, clock, 900);
        await registry.EnforceAvailabilityAsync();
        await registry.EnforceAvailabilityAsync();
        Assert.Equal(0, registry.ActiveCount);
        Assert.Throws<HubException>(() => registry.Start(conversation, 1, "a", new string('x', 32)));
        Assert.Throws<HubException>(() => registry.Signal(new(call.Id, 1, "screen", Sharing: true), 1, "a"));
        Assert.Throws<HubException>(() => registry.Signal(new(call.Id, 1, "camera", Sharing: true), 1, "a"));
        Assert.Throws<HubException>(() => registry.Resume(call.Id, 1, "a", new string('x', 32)));
        await Assert.ThrowsAsync<HubException>(() => registry.CredentialsAsync(call.Id, 1, "a", default));
        await registry.SweepAsync(default);
        Assert.True(turn.Revoked > 0);
    }

    [Fact]
    public async Task ManualDisableClosesCallsAndEnableRequiresAnotherMeasurement()
    {
        var (policy, clock, options) = Setup();
        Measure(policy, clock, 1);
        var registry = new CallRegistry(options, new VoiceCallTests.HubContext(), new VoiceCallTests.Turn(), clock, NullLogger<CallRegistry>.Instance, policy);
        registry.Start(new(7, 10, 20, new[] { new CallMember(1, "a", null), new CallMember(2, "b", null) }), 1, "a", new string('x', 32));
        policy.SetManualDisabled(true);
        await registry.EnforceAvailabilityAsync();
        Assert.Equal(0, registry.ActiveCount);
        Assert.Equal("ManuallyDisabled", policy.Availability.Status);
        policy.SetManualDisabled(true);
        policy.SetManualDisabled(false);
        Assert.Equal("TelemetryUnavailable", policy.Availability.Status);
        Measure(policy, clock, 2);
        Assert.True(policy.Availability.Enabled);
    }

    [Fact]
    public async Task CrossingThresholdRejectsAllConcurrentNewAdmissions()
    {
        var (policy, clock, options) = Setup();
        Measure(policy, clock, 900);
        var registry = new CallRegistry(options, new VoiceCallTests.HubContext(), new VoiceCallTests.Turn(), clock, NullLogger<CallRegistry>.Instance, policy);
        await Task.WhenAll(Enumerable.Range(1, 20).Select(i => Task.Run(() => Assert.Throws<HubException>(() =>
            registry.Start(new(i, 10, 20, new[] { new CallMember(i * 2, "a", null), new CallMember(i * 2 + 1, "b", null) }), i * 2, "a", new string('x', 32))))));
        Assert.Equal(0, registry.ActiveCount);
    }

    private sealed class PendingTurn : ITurnClient
    {
        public TaskCompletionSource<TurnCredentials> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Revoked;
        public Task<TurnCredentials> GenerateAsync(CancellationToken ct) => Result.Task;

        public Task RevokeAsync(string username, CancellationToken ct)
        {
            Revoked++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task CredentialIssuedDuringQuotaCrossingIsNeverReleasedAndIsQueuedForRevoke()
    {
        var (policy, clock, options) = Setup();
        Measure(policy, clock, 899);
        var turn = new PendingTurn();
        var registry = new CallRegistry(options, new VoiceCallTests.HubContext(), turn, clock, NullLogger<CallRegistry>.Instance, policy);
        var call = registry.Start(new(7, 10, 20, new[] { new CallMember(1, "a", null), new CallMember(2, "b", null) }), 1, "a", new string('x', 32));
        registry.Act(call.Id, 2, "b", "accept", new string('y', 32));
        var credentials = registry.CredentialsAsync(call.Id, 1, "a", default);
        Measure(policy, clock, 900);
        turn.Result.SetResult(new(new[] { new TurnServer(new[] { "turn:turn.cloudflare.com:3478" }, "temp", "ephemeral") }, clock.Now.AddHours(1)));
        await Assert.ThrowsAsync<HubException>(() => credentials);
        await registry.EnforceAvailabilityAsync();
        await registry.SweepAsync(default);
        Assert.Equal(0, registry.ActiveCount);
        Assert.Equal(1, turn.Revoked);
    }

    [Fact]
    public void AccountWideOperationsAreSystemAdminOnlyAndPublicDtoContainsNoUsage()
    {
        Assert.Equal("system_admin", typeof(CallOperationsController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
        Assert.Equal(new[] { "Enabled", "Status", "Reason", "Version" }, typeof(CallAvailability).GetProperties().Select(p => p.Name));
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private sealed class Handler(Func<string, string> response, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<string> Requests = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Requests.Add(body);
            return new(code) { Content = new StringContent(response(body), Encoding.UTF8, "application/json") };
        }
    }

    private static string Settings(long retention = 2678400)
        => "{\"data\":{\"viewer\":{\"accounts\":[{\"settings\":{\"callsTurnUsageAdaptiveGroups\":{\"enabled\":true,\"availableFields\":[\"sum_egressBytes\",\"sum_ingressBytes\"],\"maxDuration\":2678400,\"maxPageSize\":1000,\"notOlderThan\":"
            + retention
            + "}}}]}},\"errors\":null}";

    [Fact]
    public async Task CloudflareClientUsesAllKeysAggregationAndSeparateToken()
    {
        var (_, clock, _) = Setup();
        var handler = new Handler(body => body.Contains("settings")
            ? Settings()
            : "{\"data\":{\"viewer\":{\"accounts\":[{\"usage\":[{\"sum\":{\"egressBytes\":899000000000,\"ingressBytes\":1000000000000}}]}]}},\"errors\":null}");
        var result = await new CloudflareUsageClient(new Factory(handler), Options(), clock).ReadAsync(Options().PeriodAt(clock.Now)!, default);
        Assert.Equal(899_000_000_000m, result.EgressBytes);
        Assert.Equal(2, handler.Requests.Count);
        Assert.DoesNotContain("keyId", handler.Requests[1]);
        Assert.Contains("limit:1", handler.Requests[1]);
        Assert.DoesNotContain("dimensions", handler.Requests[1]);
    }

    [Theory]
    [InlineData("{\"errors\":[{\"message\":\"private provider error\"}],\"data\":{}}")]
    [InlineData("{}")]
    [InlineData("{\"data\":{\"viewer\":{\"accounts\":[]}}}")]
    public async Task MalformedPartialAndPermissionResponsesNeverBecomeZeroUsage(string json)
    {
        var (_, clock, _) = Setup();
        var client = new CloudflareUsageClient(new Factory(new Handler(_ => json)), Options(), clock);
        await Assert.ThrowsAnyAsync<Exception>(() => client.ReadAsync(Options().PeriodAt(clock.Now)!, default));
    }

    [Fact]
    public async Task IncompleteRetentionCannotUnderCountMonth()
    {
        var (_, clock, _) = Setup();
        var handler = new Handler(_ => Settings(86400));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new CloudflareUsageClient(new Factory(handler), Options(), clock).ReadAsync(
            Options().PeriodAt(clock.Now)!,
            default));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DurationLimitedDatasetUsesDisjointDayAggregatesRatherThanTruncatedTopKeys()
    {
        var (_, clock, _) = Setup();
        clock.Now = Anchor.AddDays(2);
        var handler = new Handler(body => body.Contains("settings") ? Settings().Replace("\"maxDuration\":2678400", "\"maxDuration\":86400")
            : "{\"data\":{\"viewer\":{\"accounts\":[{\"usage\":[{\"sum\":{\"egressBytes\":100,\"ingressBytes\":200}}]}]}}}");
        var result = await new CloudflareUsageClient(new Factory(handler), Options(), clock).ReadAsync(Options().PeriodAt(clock.Now)!, default);
        Assert.Equal(300m, result.EgressBytes);
        Assert.Equal(4, handler.Requests.Count);
    }

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new TaskCanceledException();
    }

    [Fact]
    public async Task AnalyticsTimeoutCannotCreateSuccessfulMeasurement()
    {
        var (_, clock, _) = Setup();
        var client = new CloudflareUsageClient(new Factory(new TimeoutHandler()), Options(), clock);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadAsync(Options().PeriodAt(clock.Now)!, default));
    }
}
