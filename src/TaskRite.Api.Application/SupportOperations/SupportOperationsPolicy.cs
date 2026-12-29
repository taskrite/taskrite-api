using TaskRite.Api.Application.SupportOperations.Models;

namespace TaskRite.Api.Application.SupportOperations;

public static class SupportOperationsPolicy
{
    public const string SlaWarning = "SLAWarning";
    public const string SlaBreached = "SLABreached";
    public const string SlaEscalated = "SLAEscalated";

    private const int MaxPolicyMinutes = 525600; // one year
    private const int MaxRecipients = 100;

    public static readonly string[] Events =
    [
        "TicketCreated", "TicketAssigned", "TicketTransferred", "CustomerReplied", "InternalNoteAdded",
        SlaWarning, SlaBreached, SlaEscalated
    ];

    public static bool Closed(string? status) =>
        status is null
        || status.Equals("resolved", StringComparison.OrdinalIgnoreCase)
        || status.Equals("closed", StringComparison.OrdinalIgnoreCase)
        || status.Equals("completed", StringComparison.OrdinalIgnoreCase);

    // Deadlines are supplied by the existing SLA engine, never recalculated using wall-clock targets here.
    public static string? Due(DateTimeOffset now, DateTimeOffset deadline, bool completed, int? warningMinutes, int? escalationMinutes)
    {
        if (completed)
            return null;
        if (escalationMinutes is >= 0 && now >= deadline.AddMinutes(escalationMinutes.Value))
            return SlaEscalated;
        if (now >= deadline)
            return SlaBreached;
        return warningMinutes is > 0 && now >= deadline.AddMinutes(-warningMinutes.Value) ? SlaWarning : null;
    }

    /// <summary>A preference update must name every event exactly once.</summary>
    public static bool AreCompletePreferences(SupportNotificationPreference[] preferences) =>
        preferences.Length == Events.Length
        && preferences.Select(preference => preference.EventType).Distinct().Count() == Events.Length
        && preferences.All(preference => Events.Contains(preference.EventType));

    public static bool IsValidEscalationPolicy(SupportEscalationPolicy policy) =>
        policy.WarningMinutes is null or (> 0 and <= MaxPolicyMinutes)
        && policy.EscalationMinutes is null or (>= 0 and <= MaxPolicyMinutes)
        && policy.RecipientUserIds.Length <= MaxRecipients
        && policy.RecipientUserIds.All(userId => userId > 0);
}
