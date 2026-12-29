using TaskRite.Api.Application.Dashboard.Models;

namespace TaskRite.Api.Application.Dashboard;

/// <summary>The widgets a dashboard can show, and who may see which of them.</summary>
internal static class DashboardWidgetCatalog
{
    internal const string DevelopmentFlowCapability = "dashboard.widget.development-flow";

    private const string TasksCapability = "dashboard.tasks.view";
    private const string SupportCapability = "dashboard.support.view";
    private const string DefaultDepartmentCode = "GENERAL";

    private static readonly DashboardWidgetDto[] Widgets =
    [
        new() { Key = "personal-summary", Title = "Personal summary", Category = "Personal Productivity", Area = "summary", DefaultSize = "full", SortOrder = 10 },
        new() { Key = "my-work", RequiredCapabilities = [TasksCapability], Title = "My work", Category = "Tasks & Work", Area = "main", DefaultSize = "large", SortOrder = 20 },
        new() { Key = "active-sprint", RequiredCapabilities = [TasksCapability], Title = "Active sprint", Category = "Tasks & Work", Area = "main", DefaultSize = "medium", SortOrder = 25 },
        new() { Key = "today-agenda", RequiredCapabilities = [TasksCapability], Title = "Today", Category = "Personal Productivity", Area = "sidebar", DefaultSize = "medium", SortOrder = 28 },
        new() { Key = "quick-actions", Title = "Quick actions", Category = "Personal Productivity", Area = "sidebar", DefaultSize = "small", SortOrder = 30 },
        new() { Key = "activity-feed", Title = "Recent activity", Category = "Activity", Area = "sidebar", DefaultSize = "medium", SortOrder = 40 },
        new() { Key = "support-queue", RequiredCapabilities = [SupportCapability], Title = "Support queue", Category = "Support", Area = "sidebar", DefaultSize = "medium", SortOrder = 50 },
        new() { Key = "delivery-rhythm", RequiredCapabilities = [TasksCapability], Title = "Delivery rhythm", Category = "Team Insights", Area = "main", DefaultSize = "wide", SortOrder = 55 },
        new() { Key = "department-insights", Title = "Department insights", Category = "Team Insights", Area = "main", DefaultSize = "small", SortOrder = 60 },
        new() { Key = "development-flow", RequiredCapabilities = [DevelopmentFlowCapability], Title = "Development flow", Category = "Development", Area = "main", DefaultSize = "large", SortOrder = 70 },
        new() { Key = "team-capacity", RequiredCapabilities = ["dashboard.team.view"], Title = "Team capacity", Category = "Team Insights", Area = "main", DefaultSize = "medium", SortOrder = 80 },
        new() { Key = "team-weekly", RequiredCapabilities = ["dashboard.team.weekly.view"], Title = "Weekly team statistics", Category = "Team Insights", Area = "main", DefaultSize = "full", SortOrder = 85 }
    ];

    internal static bool IsKnown(string key) => Widgets.Any(widget => widget.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The widgets the capabilities allow, in catalog order. The department only decides which of them are
    /// recommended; it never grants or removes access.
    /// </summary>
    internal static IReadOnlyCollection<DashboardWidgetDto> EligibleFor(string departmentCategoryCode, IReadOnlyCollection<string> capabilities)
    {
        var departmentCode = string.IsNullOrWhiteSpace(departmentCategoryCode) ? DefaultDepartmentCode : departmentCategoryCode.Trim().ToUpperInvariant();
        var granted = capabilities.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Widgets
            .Where(widget => IsAccessible(widget, granted))
            .OrderBy(widget => widget.SortOrder)
            .Select(widget => CopyWithRecommendation(widget, IsRecommendedForDepartment(widget.Key, departmentCode)))
            .ToArray();
    }

    private static bool IsAccessible(DashboardWidgetDto widget, HashSet<string> granted)
        // These widgets summarize tasks and support requests, so either capability is enough.
        => widget.Key is "personal-summary" or "activity-feed" or "department-insights"
            ? granted.Contains(TasksCapability) || granted.Contains(SupportCapability)
            : widget.RequiredCapabilities.All(granted.Contains);

    private static bool IsRecommendedForDepartment(string widgetKey, string departmentCode) => widgetKey switch
    {
        "personal-summary" or "quick-actions" or "activity-feed" or "my-work" or "support-queue" or "team-weekly" => true,
        "delivery-rhythm" or "development-flow" => departmentCode is "IT" or "SOFTWARE" or "SOFTWARE_DEVELOPMENT" or "PRODUCT" or "BUSINESS_ANALYSIS" or "ADMINISTRATION",
        "team-capacity" => departmentCode is "IT" or "SOFTWARE" or "OPERATIONS" or "SUPPORT" or "PRODUCT" or "BUSINESS_ANALYSIS" or "ADMINISTRATION",
        "department-insights" => departmentCode is not DefaultDepartmentCode,
        _ => false
    };

    private static DashboardWidgetDto CopyWithRecommendation(DashboardWidgetDto widget, bool isRecommended) => new()
    {
        Key = widget.Key,
        Title = widget.Title,
        Category = widget.Category,
        Area = widget.Area,
        DefaultSize = widget.DefaultSize,
        SortOrder = widget.SortOrder,
        RequiredCapabilities = widget.RequiredCapabilities,
        IsRecommended = isRecommended
    };
}
