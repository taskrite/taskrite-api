namespace TaskRite.Api.Application.SupportOperations.Models;

public sealed record SupportNotificationPreference(string EventType, bool Enabled);

public sealed record SupportEscalationPolicy(
    bool Enabled,
    int? WarningMinutes,
    int? EscalationMinutes,
    bool NotifyAssignee,
    int[] RecipientUserIds,
    bool MandatorySla,
    long Version);

public sealed record SupportSlaEvent(string Target, DateTimeOffset Deadline, string EventType, DateTimeOffset CreatedAt);
