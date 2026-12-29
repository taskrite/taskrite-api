using System.Text.Json.Serialization;
namespace TaskRite.Api.Application.Dashboard.Models;

public sealed class DashboardStatsDto
{
    public DashboardPersonalWorkDto? PersonalWork { get; set; }
    public List<DashboardPersonalTaskDto> MyTasks { get; set; } = new();
    public List<DashboardActiveSprintDto> ActiveSprints { get; set; } = new();
    public bool SprintDataAvailable { get; set; }
    public IReadOnlyCollection<string> Capabilities { get; set; } = Array.Empty<string>();
    public string RangeStart { get; set; } = "";
    public string RangeEnd { get; set; } = "";
    public string DataTimeZone { get; set; } = "";
    public List<DashboardDepartmentInsight> DepartmentBreakdown { get; set; } = new();
    public int TotalTasks { get; set; }
    public int CompletedTasks { get; set; }
    public decimal TotalHours { get; set; }
    public int TeamMembers { get; set; }
    public int OpenSupportTickets { get; set; }
    public int WeeklyTotalTasks { get; set; }
    public int WeeklyCompletedTasks { get; set; }
    public int WeeklyInProgressTasks { get; set; }
    public int WeeklyPendingTasks { get; set; }
    public int TotalTodos { get; set; }
    public int CompletedTodos { get; set; }
    public int OpenIssues { get; set; }
    public int CompletionRate { get; set; }
    public List<TaskStatusItem> TaskStatusData { get; set; } = new();
    public List<TaskStatusItem> MyWorkStatusData { get; set; } = new();
    public int MyOpenTaskCount { get; set; }
    public int AwaitingActionCount { get; set; }
    public List<DashboardRecentActivityItem> RecentActivities { get; set; } = new();
    public List<WeeklyProgressItem> WeeklyProgressData { get; set; } = new();
    public List<TeamPerformanceItem> TeamPerformanceData { get; set; } = new();
    public List<OpenTaskItem> OpenTasks { get; set; } = new();
    public List<SupportTicketItem> SupportTickets { get; set; } = new();
    public List<AttentionItem> AttentionItems { get; set; } = new();
    public AttentionSummaryDto AttentionSummary { get; set; } = new();
    public int CriticalTickets { get; set; }
    public decimal TaskCompletionRate { get; set; }
    public decimal TicketResolutionRate { get; set; }
    public decimal SLAComplianceRate { get; set; }
    public int SLAObservationCount { get; set; }
    public decimal AvgTaskCompletionTimeMinutes { get; set; }
    /// <summary>self, department or product: whose actions RecentActivities contains.</summary>
    public string ActivityScope { get; set; } = "self";
    /// <summary>Completions only (done tasks, resolved/closed tickets); null unless the caller may read team data.</summary>
    public DashboardTeamWeeklyDto? TeamWeekly { get; set; }
    public decimal? AverageFirstResponseMinutes { get; set; }
    public int FirstResponseObservationCount { get; set; }
}

public sealed class DashboardDepartmentContextDto
{
    public int? Id { get; set; }
    public string Name { get; set; } = "General";
    public string CategoryCode { get; set; } = "GENERAL";
    public string CategoryName { get; set; } = "General";
    public string DashboardTemplateKey { get; set; } = "general";
    public bool IsPrimary { get; set; }
}

public sealed class DashboardContextDto
{
    public IReadOnlyCollection<DashboardDepartmentContextDto> Departments { get; set; } = Array.Empty<DashboardDepartmentContextDto>();
    public string Position { get; set; } = "";
    public bool IsProductManager { get; set; }
    public bool CanCustomize { get; set; } = true;
    public DashboardLayoutDto DefaultLayout { get; set; } = DashboardLayoutDto.Default();
    public DashboardDepartmentContextDto ActiveDepartment { get; set; } = new();
    public IReadOnlyCollection<string> Permissions { get; set; } = Array.Empty<string>();
    public IReadOnlyCollection<DashboardWidgetDto> EligibleWidgets { get; set; } = Array.Empty<DashboardWidgetDto>();
    public DashboardLayoutDto Layout { get; set; } = DashboardLayoutDto.Default();
}

public sealed class DashboardWidgetDto
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "Tasks & Work";
    public string Area { get; set; } = "main";
    public string DefaultSize { get; set; } = "medium";
    public int SortOrder { get; set; }
    public IReadOnlyCollection<string> RequiredCapabilities { get; set; } = Array.Empty<string>();
    public bool IsRecommended { get; set; } = true;
}

public sealed class DashboardLayoutDto
{
    public bool IsInherited { get; set; }
    public int RowHeight { get; set; } = 64;
    public int Version { get; set; } = 1;
    public List<DashboardLayoutWidgetDto> Widgets { get; set; } = new();

    public static DashboardLayoutDto Default() => new();
}

public sealed class DashboardPersonalWorkDto
{
    public int Open { get; set; }
    public int Overdue { get; set; }
    public int DueToday { get; set; }
    public int Upcoming { get; set; }
    public int HighPriority { get; set; }
    public int CompletedInPeriod { get; set; }
}
public sealed class DashboardPersonalTaskDto
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Status { get; set; } = "";
    public string Column { get; set; } = "";
    public string? DueDate { get; set; }
}
public sealed class DashboardActiveSprintDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? RemainingDays { get; set; }
    public int TotalTasks { get; set; }
    public int CompletedTasks { get; set; }
}

public sealed class DashboardLayoutWidgetDto
{
    public string Key { get; set; } = string.Empty;
    public bool Visible { get; set; } = true;
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; } = 4;
    public int H { get; set; } = 2;
}

public sealed class SaveDashboardLayoutRequest
{
    public int? DepartmentId { get; set; }
    public string? DepartmentCategoryCode { get; set; }
    public DashboardLayoutDto? Layout { get; set; }
}

public sealed class TaskStatusItem
{
    public string Name { get; set; } = string.Empty;
    public int Value { get; set; }
    public string Color { get; set; } = string.Empty;
}

public sealed class WeeklyProgressItem
{
    public DateTime Date { get; set; }
    public string Day { get; set; } = string.Empty;
    public int Completed { get; set; }
    public int Created { get; set; }
    public int OpenTasks { get; set; }
}

public sealed class TeamPerformanceItem
{
    public string Name { get; set; } = string.Empty;
    public int Tasks { get; set; }
    public int Completed { get; set; }
    public decimal? Hours { get; set; }
}

public sealed class OpenTaskItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string Assignee { get; set; } = string.Empty;
    public string Column { get; set; } = string.Empty;
    public string DueDate { get; set; } = string.Empty;
}

public sealed class SupportTicketItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string CreatedDate { get; set; } = string.Empty;
    public string SlaStatus { get; set; } = string.Empty;
}

public sealed class AttentionSummaryDto
{
    public int OverdueTasks { get; set; }
    public int DueTodayTasks { get; set; }
    public int HighPriorityTasks { get; set; }
    public int UnassignedTickets { get; set; }
}

public sealed class AttentionItem
{
    public string Id { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Tone { get; set; } = string.Empty;
    public string Meta { get; set; } = string.Empty;
    public int Score { get; set; }
}


public sealed class DashboardTeamWeeklyDto
{
    public List<DashboardTeamWeekDto> Weeks { get; set; } = new();
    public List<DashboardTeamMemberStatsDto> Members { get; set; } = new();
    public decimal? AverageResolutionMinutes { get; set; }
}

public sealed class DashboardTeamWeekDto
{
    public string WeekStart { get; set; } = "";
    public int CompletedTasks { get; set; }
    public int ResolvedTickets { get; set; }
}

public sealed class DashboardTeamMemberStatsDto
{
    [JsonIgnore]
    public int? UserId { get; set; }
    public string Name { get; set; } = "";
    public int CompletedTasks { get; set; }
    public int ResolvedTickets { get; set; }
}

public sealed class DashboardRecentActivityItem
{
    public string Id { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    [JsonIgnore]
    public int? ActorUserId { get; set; }
    public bool IsSelf { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Field { get; set; }
    public string? Value { get; set; }
    public DateTime OccurredAt { get; set; }
}
