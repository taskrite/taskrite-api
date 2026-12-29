namespace TaskRite.Api.Application.Dashboard.Models;

public sealed class DashboardQuery
{
    public int? DepartmentId { get; set; }
    public string Period { get; set; } = "week";
    public bool IsValid => (DepartmentId is null or > 0) && Period is "week" or "lastweek" or "last7" or "last30";
}

public sealed class DashboardAccessSnapshot
{
    public bool ProductAccessible { get; set; }
    public bool TaskRead { get; set; }
    public bool TeamRead { get; set; }
    public bool ClockworkRead { get; set; }
    public string Position { get; set; } = "";
    /// <summary>Departments in which the user holds the department manager role.</summary>
    public IReadOnlyCollection<int> ManagedDepartmentIds { get; set; } = Array.Empty<int>();
    public bool DepartmentLead => ManagedDepartmentIds.Count > 0;
    public IReadOnlyCollection<DashboardDepartmentContextDto> Departments { get; set; } = Array.Empty<DashboardDepartmentContextDto>();
    public bool CanSelect(int? id) => id is null || Departments.Any(d => d.Id == id);
    public DashboardDepartmentContextDto Department(int? id) => Departments.FirstOrDefault(d => id.HasValue ? d.Id == id : d.IsPrimary) ?? Departments.FirstOrDefault() ?? new();
    public IReadOnlyCollection<string> Capabilities => new[] {
        TaskRead ? "dashboard.tasks.view" : "",
        TeamRead && TaskRead ? "dashboard.team.view" : "",
        Departments.Count > 0 ? "dashboard.support.view" : "",
        ClockworkRead ? "dashboard.clockwork.view" : "",
        // Weekly team statistics: product leads for the product, department managers for their departments.
        (TeamRead && TaskRead) || DepartmentLead ? "dashboard.team.weekly.view" : "",
        DepartmentLead ? "dashboard.department.lead" : ""
    }.Where(c => c.Length > 0).ToArray();
}

public sealed class DashboardDepartmentInsight
{
    public int DepartmentId { get; set; }
    public string Name { get; set; } = "";
    public int OpenRequests { get; set; }
}

public sealed class DashboardLayoutConflictException : Exception { }
