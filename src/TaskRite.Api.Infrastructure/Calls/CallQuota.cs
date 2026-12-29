using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;

namespace TaskRite.Api.Infrastructure.Calls;

public record CallAvailability(bool Enabled, string Status, string Reason, long Version);
public record CallUsagePeriod(DateTimeOffset Start, DateTimeOffset End);
public record CallUsageMeasurement(CallUsagePeriod Period, decimal EgressBytes, decimal IngressBytes, DateTimeOffset QueriedAt);
public record CallQuotaStatus(CallAvailability Availability, CallUsagePeriod? Period, DateTimeOffset? LastSuccessfulSync,
    decimal? TurnEgressGb, decimal? OperationalRemainingGb, decimal? FreeAllowanceRemainingGb,
    decimal OperationalCutoffGb, decimal FreeAllowanceGb, string WarningLevel, string? TelemetryError,
    bool MeasurementCurrent, string State, string Source = "cloudflare_graphql_analytics_not_invoice");

public sealed class CallQuotaOptions
{
    public string AccountId { get; init; } = "";
    public string AnalyticsToken { get; init; } = "";
    public decimal SoftLimitGb { get; init; } = 900;
    public decimal HardLimitGb { get; init; } = 1000;
    public int PollSeconds { get; init; } = 300;
    public int MaxStalenessSeconds { get; init; } = 600;
    public int NearLimitMaxAgeSeconds { get; init; } = 120;
    public bool PeriodConfirmed { get; init; }
    // Dedicated TURN-only account confirmed by the operator; no assumed SFU dataset or fake total.
    public bool TurnOnlyAccountConfirmed { get; init; }
    public DateTimeOffset? PeriodAnchorUtc { get; init; }
    public bool Valid => SoftLimitGb > 0 && SoftLimitGb <= 900 && HardLimitGb > SoftLimitGb && HardLimitGb <= 1000;
    public bool AnalyticsConfigured => Regex.IsMatch(AccountId, "^[a-fA-F0-9]{32}$") && !string.IsNullOrWhiteSpace(AnalyticsToken);
    public static CallQuotaOptions Read(IConfiguration c)
    {
        DateTimeOffset? anchor = DateTimeOffset.TryParse(c["TASKRITE_CALLS_QUOTA_PERIOD_ANCHOR_UTC"], CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var parsed) && parsed.Offset == TimeSpan.Zero && parsed.TimeOfDay == TimeSpan.Zero ? parsed : null;
        return new()
        {
            AccountId = c["CLOUDFLARE_ACCOUNT_ID"] ?? "",
            AnalyticsToken = c["CLOUDFLARE_ANALYTICS_API_TOKEN"] ?? "",
            SoftLimitGb = c.GetValue("TASKRITE_CALLS_MONTHLY_SOFT_LIMIT_GB", 900m),
            HardLimitGb = c.GetValue("TASKRITE_CALLS_MONTHLY_HARD_LIMIT_GB", 1000m),
            PollSeconds = Math.Clamp(c.GetValue("TASKRITE_CALLS_USAGE_POLL_SECONDS", 300), 60, 900),
            MaxStalenessSeconds = Math.Clamp(c.GetValue("TASKRITE_CALLS_USAGE_MAX_STALENESS_SECONDS", 600), 60, 1800),
            NearLimitMaxAgeSeconds = Math.Clamp(c.GetValue("TASKRITE_CALLS_USAGE_NEAR_LIMIT_MAX_AGE_SECONDS", 120), 15, 120),
            PeriodConfirmed = c.GetValue<bool>("TASKRITE_CALLS_QUOTA_PERIOD_CONFIRMED"),
            TurnOnlyAccountConfirmed = c.GetValue<bool>("TASKRITE_CALLS_QUOTA_TURN_ONLY_ACCOUNT_CONFIRMED"),
            PeriodAnchorUtc = anchor
        };
    }
    public CallUsagePeriod? PeriodAt(DateTimeOffset now)
    {
        if (!PeriodConfirmed || PeriodAnchorUtc is not { } anchor || now < anchor)
            return null;
        now = now.ToUniversalTime();
        var months = (now.Year - anchor.Year) * 12 + now.Month - anchor.Month;
        var start = anchor.AddMonths(months);
        if (start > now)
            start = anchor.AddMonths(--months);
        return new(start, anchor.AddMonths(months + 1));
    }
}

// Single-instance policy. All admissions re-evaluate freshness; no startup grace period.
public sealed class CallQuotaPolicy(CallOptions calls, CallQuotaOptions options, TimeProvider clock)
{
    private const decimal BytesPerGb = 1_000_000_000m;
    // Usage from which the policy polls more often and accepts only fresher measurements.
    private const decimal CriticalGb = 850;
    private const decimal WarningGb = 750;
    private const int NearLimitPollSeconds = 60;

    private const string Available = "Available";
    private const string Warning = "Warning";
    private const string Blocked = "Blocked";
    private const string TelemetryUnavailable = "TelemetryUnavailable";

    private readonly object gate = new();
    private CallUsageMeasurement? measurement;
    private DateTimeOffset? lastSuccessfulSync;
    private DateTimeOffset? blockedPeriod;
    private bool manualDisabled;
    private string? telemetryError;
    private long version;
    private string previousSignature = "";
    public CallUsagePeriod? CurrentPeriod => options.PeriodAt(clock.GetUtcNow());
    public bool CanQuery => calls.Enabled && options.Valid && options.AnalyticsConfigured && options.TurnOnlyAccountConfirmed && CurrentPeriod is not null;
    public int PollSeconds
    {
        get
        {
            lock (gate)
                return measurement?.EgressBytes >= CriticalGb * BytesPerGb ? Math.Min(options.PollSeconds, NearLimitPollSeconds) : options.PollSeconds;
        }
    }

    public void Apply(CallUsageMeasurement value)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (value.Period != CurrentPeriod || value.QueriedAt < value.Period.Start || value.QueriedAt > now || value.EgressBytes < 0 || value.IngressBytes < 0)
                throw new InvalidOperationException("Invalid usage measurement.");
            // Analytics may revise historical aggregates; never lower this process's same-period high-water mark.
            if (measurement?.Period == value.Period && value.EgressBytes < measurement.EgressBytes)
                value = value with { EgressBytes = measurement.EgressBytes };
            measurement = value;
            lastSuccessfulSync = now;
            telemetryError = null;
            if (value.EgressBytes >= options.SoftLimitGb * BytesPerGb)
                blockedPeriod = value.Period.Start;
        }
    }

    public void Failure(string code = "analytics_unavailable")
    {
        lock (gate)
            telemetryError = code;
    }

    public void SetManualDisabled(bool disabled)
    {
        lock (gate)
        {
            if (manualDisabled == disabled)
                return;
            manualDisabled = disabled;
            // Enabling never grants permission on an old cache; a new successful sync is mandatory.
            if (!disabled)
                measurement = null;
        }
    }

    public CallQuotaStatus Status()
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var period = CurrentPeriod;
            var usedGb = measurement is not null && measurement.Period == period ? measurement.EgressBytes / BytesPerGb : (decimal?)null;
            var fresh = usedGb is not null && IsFresh(measurement!, usedGb.Value, now);
            var (state, reason) = Evaluate(period, usedGb, fresh);
            // Warning bands belong to platform operations, not to tenant-facing account-wide telemetry.
            var publicStatus = state == Warning ? Available : state;
            var signature = publicStatus + ":" + reason;
            if (signature != previousSignature)
            {
                previousSignature = signature;
                version++;
            }
            return new CallQuotaStatus(
                new CallAvailability(state is Available or Warning, publicStatus, reason, version),
                period, lastSuccessfulSync, usedGb, Remaining(options.SoftLimitGb, usedGb), Remaining(options.HardLimitGb, usedGb),
                options.SoftLimitGb, options.HardLimitGb, WarningLevel(state, usedGb), TelemetryProblem(period), fresh, state);
        }
    }

    private bool IsFresh(CallUsageMeasurement usage, decimal usedGb, DateTimeOffset now)
    {
        var maxAgeSeconds = usedGb >= CriticalGb
            ? Math.Min(options.MaxStalenessSeconds, options.NearLimitMaxAgeSeconds)
            : options.MaxStalenessSeconds;
        return now >= usage.QueriedAt && now - usage.QueriedAt < TimeSpan.FromSeconds(maxAgeSeconds);
    }

    private (string State, string Reason) Evaluate(CallUsagePeriod? period, decimal? usedGb, bool fresh)
    {
        if (!calls.Enabled || manualDisabled)
            return ("ManuallyDisabled", "manually_disabled");
        if (period is not null && blockedPeriod == period.Start)
            return (Blocked, "quota_exceeded");
        if (!options.Valid || !options.AnalyticsConfigured || !options.TurnOnlyAccountConfirmed || period is null || !fresh)
            return (TelemetryUnavailable, "telemetry_unavailable");
        if (string.IsNullOrWhiteSpace(calls.KeyId) || string.IsNullOrWhiteSpace(calls.ApiToken))
            return (TelemetryUnavailable, "service_unavailable");
        return (usedGb >= WarningGb ? Warning : Available, "");
    }

    private string? TelemetryProblem(CallUsagePeriod? period)
    {
        if (!options.Valid)
            return "invalid_quota_configuration";
        if (!options.TurnOnlyAccountConfirmed)
            return "account_scope_unverified";
        if (period is null)
            return "period_unverified";
        return options.AnalyticsConfigured ? telemetryError : "analytics_configuration_missing";
    }

    private static decimal? Remaining(decimal limitGb, decimal? usedGb) => usedGb is { } used ? Math.Max(0, limitGb - used) : null;

    private static string WarningLevel(string state, decimal? usedGb)
    {
        if (state == Blocked)
            return "Blocked";
        return usedGb switch
        {
            >= CriticalGb => "Critical",
            >= WarningGb => "Info",
            _ => "None"
        };
    }

    public CallAvailability Availability => Status().Availability;

    public void RequireAvailable()
    {
        var state = Availability;
        if (!state.Enabled)
            throw new HubException("CALL_UNAVAILABLE:" + state.Reason);
    }
}
