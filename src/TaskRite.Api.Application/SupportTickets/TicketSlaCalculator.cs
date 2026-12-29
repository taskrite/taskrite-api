using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public static class TicketSlaCalculator
{
    private const int DueSoonProgressPercent = 85;
    private const int MinimumFirstResponseWarningMinutes = 15;

    /// <summary>The breach facts of one ticket, before they are turned into a status for people.</summary>
    private sealed record SlaState(bool IsClosed, bool IsUnverifiable, bool HasFirstResponse, bool FirstResponseBreached, bool ResolutionBreached)
    {
        public bool IsBreached => FirstResponseBreached || ResolutionBreached;
    }

    private sealed record SlaVerdict(string Status, string RiskLevel, string Reason);

    public static TicketSlaDto Calculate(
        DateTime createdAt,
        DateTime? completedAt,
        string? status,
        string? priority,
        DateTime? firstOperationalResponseAt,
        IReadOnlyDictionary<string, SupportTicketSlaPolicy> policies,
        DateTime? now = null)
    {
        var normalizedPriority = (priority ?? "medium").Trim().ToLowerInvariant();
        var policy = policies.TryGetValue(normalizedPriority, out var custom) ? custom : DefaultPolicy(normalizedPriority);
        var current = now ?? TurkeyTime.Now;
        var firstDue = createdAt.AddMinutes(policy.FirstResponseMinutes);
        var resolutionDue = createdAt.AddMinutes(policy.ResolutionMinutes);

        var closed = (status ?? "").Trim().ToLowerInvariant() is "resolved" or "closed" or "completed";
        // Do not use today's clock or unverified history to manufacture a terminal boundary.
        // A timestamp before creation is structurally invalid. Reopen retains the original completion.
        var validCompletion = completedAt.HasValue && completedAt.Value >= createdAt;
        var unverifiable = closed && !validCompletion;
        var hasResponse = firstOperationalResponseAt.HasValue && firstOperationalResponseAt.Value >= createdAt;

        // Where each clock stopped: at the event itself, or at "now" while the ticket is open. Null when unknown.
        DateTime? resolutionEndpoint = closed ? null : current;
        if (closed && validCompletion)
            resolutionEndpoint = completedAt;
        var firstResponseEndpoint = hasResponse ? firstOperationalResponseAt : resolutionEndpoint;

        var state = new SlaState(
            closed,
            unverifiable,
            hasResponse,
            FirstResponseBreached: firstResponseEndpoint.HasValue && firstResponseEndpoint.Value > firstDue,
            ResolutionBreached: resolutionEndpoint.HasValue && resolutionEndpoint.Value > resolutionDue);
        var elapsed = resolutionEndpoint.HasValue ? WholeMinutes(resolutionEndpoint.Value - createdAt) : 0;
        var progress = unverifiable ? 0 : ProgressPercent(elapsed, policy.ResolutionMinutes);
        var verdict = Judge(state, progress, normalizedPriority, current, firstDue, policy.FirstResponseMinutes);

        return new TicketSlaDto
        {
            contractVersion = 2,
            isVerifiable = !unverifiable,
            unverifiableReason = UnverifiableReason(unverifiable, completedAt),
            firstResponseOutcome = FirstResponseOutcome(state, firstResponseEndpoint.HasValue),
            resolutionOutcome = ResolutionOutcome(state),
            status = verdict.Status,
            riskLevel = verdict.RiskLevel,
            reason = verdict.Reason,
            isActiveRisk = !closed && verdict.Status is "at-risk" or "breached",
            // A proven late first response remains a historical breach even if resolution is unknown.
            isHistoricalBreach = closed && state.IsBreached,
            evaluatedAt = current,
            hasFirstResponse = hasResponse,
            firstResponseAt = hasResponse ? firstOperationalResponseAt : null,
            firstResponseBreached = state.FirstResponseBreached,
            resolutionBreached = state.ResolutionBreached,
            firstResponseDueAt = firstDue,
            resolutionDueAt = resolutionDue,
            firstResponseTargetMinutes = policy.FirstResponseMinutes,
            resolutionTargetMinutes = policy.ResolutionMinutes,
            firstResponseRemainingMinutes = hasResponse || closed ? null : MinutesBetween(firstResponseEndpoint, firstDue),
            firstResponseOverdueMinutes = MinutesBetween(firstDue, firstResponseEndpoint),
            resolutionRemainingMinutes = closed ? null : MinutesBetween(resolutionEndpoint, resolutionDue),
            resolutionOverdueMinutes = MinutesBetween(resolutionDue, resolutionEndpoint),
            remainingMinutes = unverifiable ? 0 : WholeMinutes(resolutionDue - current),
            elapsedMinutes = elapsed,
            progressPercent = progress
        };
    }

    public static SupportTicketSlaPolicy DefaultPolicy(string priority) => priority switch
    {
        "critical" => new() { Priority = "critical", FirstResponseMinutes = 60, ResolutionMinutes = 480 },
        "high" => new() { Priority = "high", FirstResponseMinutes = 120, ResolutionMinutes = 1440 },
        "low" => new() { Priority = "low", FirstResponseMinutes = 1440, ResolutionMinutes = 7200 },
        _ => new() { Priority = "medium", FirstResponseMinutes = 480, ResolutionMinutes = 4320 }
    };

    private static SlaVerdict Judge(SlaState state, int progress, string priority, DateTime current, DateTime firstDue, int firstResponseMinutes)
    {
        if (state.IsUnverifiable)
            return new("unknown", "none", "unverifiable_completion");

        if (state.IsBreached)
        {
            var reason = state.ResolutionBreached ? "resolution_breached" : "first_response_breached";
            var openRisk = state.ResolutionBreached ? "critical" : "high";
            return new("breached", state.IsClosed ? "high" : openRisk, reason);
        }

        if (state.IsClosed)
            return new("met", "none", "resolved_within_sla");

        var atRiskLevel = priority is "critical" or "high" ? "high" : "medium";
        if (progress >= DueSoonProgressPercent)
            return new("at-risk", atRiskLevel, "resolution_due_soon");

        // Warn during the last quarter of the first response target, but at least 15 minutes ahead.
        var warningMinutes = Math.Max(MinimumFirstResponseWarningMinutes, firstResponseMinutes / 4);
        if (!state.HasFirstResponse && current >= firstDue.AddMinutes(-warningMinutes))
            return new("at-risk", atRiskLevel, "first_response_due_soon");

        return new("on-track", "low", "within_sla");
    }

    private static string? UnverifiableReason(bool unverifiable, DateTime? completedAt)
    {
        if (!unverifiable)
            return null;
        return completedAt.HasValue ? "completion_before_creation" : "missing_completion";
    }

    private static string FirstResponseOutcome(SlaState state, bool endpointKnown)
    {
        if (!endpointKnown)
            return "unknown";
        if (state.FirstResponseBreached)
            return "breached";
        return state.HasFirstResponse || state.IsClosed ? "met" : "pending";
    }

    private static string ResolutionOutcome(SlaState state)
    {
        if (state.IsUnverifiable)
            return "unknown";
        if (state.ResolutionBreached)
            return "breached";
        return state.IsClosed ? "met" : "pending";
    }

    private static int ProgressPercent(int elapsedMinutes, int targetMinutes) => targetMinutes <= 0
        ? 100
        : Math.Clamp((int)Math.Round(elapsedMinutes * 100m / targetMinutes), 0, 100);

    private static int WholeMinutes(TimeSpan duration) => Math.Max(0, (int)Math.Round(duration.TotalMinutes));

    /// <summary>Started minutes from <paramref name="start"/> to <paramref name="end"/>, never negative; null when either is unknown.</summary>
    private static int? MinutesBetween(DateTime? start, DateTime? end) => start.HasValue && end.HasValue
        ? Math.Max(0, (int)Math.Ceiling((end.Value - start.Value).TotalMinutes))
        : null;
}
