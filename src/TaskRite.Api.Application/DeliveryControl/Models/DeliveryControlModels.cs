using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.DeliveryControl.Models;

public sealed class DeliveryControlRequest
{
    public int DueWindowDays { get; init; } = 3;
    public int TaskPage { get; init; } = 1;
    public int TaskPageSize { get; init; } = 20;
    public int TicketPage { get; init; } = 1;
    public int TicketPageSize { get; init; } = 20;
    public string? Search { get; init; }
    public string Priority { get; init; } = "all";
    public string Risk { get; init; } = "all";
    public string Status { get; init; } = "all";
    public string WorkType { get; init; } = "all";
    public string Signal { get; init; } = "all";
    public string QuickView { get; init; } = "all";
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public int? DepartmentId { get; init; }

    public void Validate()
    {
        static bool IsOneOf(string value, params string[] allowed) => allowed.Contains(value, StringComparer.OrdinalIgnoreCase);
        if (DueWindowDays is not (1 or 3 or 7) || Page < 1 || PageSize < 1 || PageSize > 50 || DepartmentId is <= 0
            || (Search?.Length ?? 0) > 200
            || !IsOneOf(WorkType, "all", "task", "ticket")
            || !IsOneOf(Priority, "all", "critical", "high", "medium", "low")
            || !IsOneOf(Risk, "all", "critical", "high", "medium", "low")
            || !IsOneOf(Signal, "all", "attention", "risk", "overdue", "blocked", "atRisk", "needsReview", "dueSoon", "stale", "onTrack")
            || !IsOneOf(QuickView, "all", "risk", "week", "blocked", "decision", "clarification", "acceptance", "unresolved", "slaRisk", "awaitingResponse"))
            throw new ArgumentException("Invalid delivery filter.");
        if (QuickView.Equals("decision", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("decision_tracking_unavailable");
    }
}

public sealed class DeliveryControlResponse
{
    public DeliveryControlSummary Summary { get; set; } = new();
    public string Health { get; set; } = "Healthy";
    public PagedDeliveryItems Tasks { get; set; } = new();
    public PagedDeliveryItems Tickets { get; set; } = new();
    public PagedDeliveryItems Items { get; set; } = new();
    public DeliveryCapabilities Capabilities { get; set; } = new();
    public DateTime EvaluatedAt { get; set; }
    public IReadOnlyList<DeliveryControlItem> Attention { get; set; } = Array.Empty<DeliveryControlItem>();
    public IReadOnlyList<TeamWorkloadItem> Workload { get; set; } = Array.Empty<TeamWorkloadItem>();
    public IReadOnlyList<string> Departments { get; set; } = Array.Empty<string>();
}

public sealed class PagedDeliveryItems
{
    public IReadOnlyList<DeliveryControlItem> Items { get; set; } = Array.Empty<DeliveryControlItem>();
    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public int TotalCount { get; set; }
    public int TotalPages { get; set; } = 1;
}

public sealed class DeliveryControlSummary
{
    public DeliveryMetric ActiveWork { get; set; } = new();
    public DeliveryMetric AtRisk { get; set; } = new();
    public DeliveryMetric DueSoon { get; set; } = new();
    public DeliveryMetric Overdue { get; set; } = new();
    public DeliveryMetric Blocked { get; set; } = new();
    public DeliveryMetric Delayed { get; set; } = new();
    public DeliveryMetric NeedsReview { get; set; } = new();
    public DeliveryMetric Stale { get; set; } = new();
    public int OverdueTasks { get; set; }
    public int DueSoonTasks { get; set; }
    public int SlaAtRisk { get; set; }
    public int SlaBreached { get; set; }
    public int UnassignedCriticalWork { get; set; }
}

public sealed class DeliveryControlItem
{
    public string WorkType { get; set; } = "Task";
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Assignee { get; set; } = "Unassigned";
    public string? AssigneeAvatarUrl { get; set; }
    public string? AssigneeProfileImageUrl { get; set; }
    public string Department { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Status { get; set; } = "";
    public string? CanonicalStatus { get; set; }
    public int? AssigneeUserId { get; set; }
    public DateTime? LastActivityAt { get; set; }
    public string? LastActivityType { get; set; }
    public int? LastActivityUserId { get; set; }
    public string PrimarySignal { get; set; } = "onTrack";
    public IReadOnlyList<string> Signals { get; set; } = Array.Empty<string>();
    [JsonIgnore] public string SignalsJson { get; set; } = "[]";
    public string Assessment { get; set; } = "partial";
    public DateTime? FirstResponseDueAt { get; set; }
    public DateTime? FirstResponseAt { get; set; }
    public DateTime? ResolutionDueAt { get; set; }
    public bool? FirstResponseBreached { get; set; }
    public bool? ResolutionBreached { get; set; }
    public string? SlaBreachType { get; set; }
    public string? SlaState { get; set; }
    public bool? SlaPaused { get; set; }
    public int? SlaRemainingMinutes { get; set; }
    public int? OpenFollowupId { get; set; }
    public string RiskLevel { get; set; } = "Low";
    public string RiskReason { get; set; } = "";
    public string RiskReasonType { get; set; } = "";
    public DateTime? DueDate { get; set; }
    public int? RemainingMinutes { get; set; }
    public int? SlaPercentage { get; set; }
    public bool IsOverdue { get; set; }
    public int SortOrder { get; set; }
}

public sealed class DeliveryMetric
{
    public int Tasks { get; set; }
    public int Tickets { get; set; }
    public int Total => Tasks + Tickets;
}

public sealed class DeliveryCapabilities
{
    public bool AuthoritativeRisk { get; set; } = true;
    public bool GlobalPagination { get; set; } = true;
    public bool DecisionTracking { get; set; }
    public bool FollowUps { get; set; }
}

public sealed class TeamWorkloadItem
{
    public int UserId { get; set; }
    public string Name { get; set; } = "";
    public int ActiveTasks { get; set; }
    public int OverdueTasks { get; set; }
    public int DueSoonTasks { get; set; }
    public int AssignedTickets { get; set; }
    public int SlaRiskTickets { get; set; }
}
