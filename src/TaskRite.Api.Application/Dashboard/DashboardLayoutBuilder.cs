using TaskRite.Api.Application.Dashboard.Models;

namespace TaskRite.Api.Application.Dashboard;

/// <summary>Places widgets on the 12-column dashboard grid.</summary>
internal static class DashboardLayoutBuilder
{
    private const int GridColumns = 12;
    private const int CompactRowHeight = 48;
    private const int ClassicRowHeight = 64;

    private static readonly string[] MemberOrder =
        ["personal-summary", "my-work", "delivery-rhythm", "support-queue", "department-insights", "team-capacity", "team-weekly", "activity-feed", "quick-actions", "development-flow"];
    private static readonly string[] AnalystOrder =
        ["personal-summary", "my-work", "department-insights", "activity-feed", "delivery-rhythm", "support-queue", "team-capacity", "team-weekly", "quick-actions", "development-flow"];
    private static readonly string[] LeadOrder =
        ["personal-summary", "delivery-rhythm", "my-work", "team-weekly", "department-insights", "team-capacity", "support-queue", "activity-feed", "quick-actions", "development-flow"];
    private static readonly string[] DeveloperOrder =
        ["personal-summary", "my-work", "delivery-rhythm", "activity-feed", "support-queue", "team-capacity", "team-weekly", "department-insights", "quick-actions", "development-flow"];

    /// <summary>The layout of a user who saved none: recommended widgets in the order that suits their position.</summary>
    internal static DashboardLayoutDto BuildDefault(IReadOnlyCollection<DashboardWidgetDto> widgets, string position)
    {
        var layout = new DashboardLayoutDto { Version = 0, RowHeight = CompactRowHeight };
        var order = WidgetOrderFor(position);
        int x = 0, y = 0, rowHeight = 0;

        // Widgets missing from the order (index -1) come first.
        foreach (var widget in widgets.OrderBy(widget => Array.IndexOf(order, widget.Key)))
        {
            var (width, height) = DefaultSize(widget.Key);
            if (x + width > GridColumns)
            {
                x = 0;
                y += rowHeight;
                rowHeight = 0;
            }

            layout.Widgets.Add(new() { Key = widget.Key, Visible = widget.IsRecommended, X = x, Y = y, W = width, H = height });

            // A hidden widget keeps a position but takes no room.
            if (widget.IsRecommended)
            {
                x += width;
                rowHeight = Math.Max(rowHeight, height);
            }
        }

        return layout;
    }

    /// <summary>Drops widgets the user may not see and duplicates, and forces the rest inside the grid.</summary>
    internal static DashboardLayoutDto Sanitize(DashboardLayoutDto layout, IReadOnlyCollection<DashboardWidgetDto> eligibleWidgets)
    {
        var eligibleKeys = eligibleWidgets.Select(widget => widget.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sanitized = new DashboardLayoutDto
        {
            Version = Math.Max(0, layout.Version),
            RowHeight = layout.RowHeight == CompactRowHeight ? CompactRowHeight : ClassicRowHeight,
            IsInherited = layout.IsInherited
        };

        foreach (var widget in layout.Widgets.OrderBy(widget => widget.Y).ThenBy(widget => widget.X))
        {
            if (string.IsNullOrWhiteSpace(widget.Key) || !eligibleKeys.Contains(widget.Key) || !seen.Add(widget.Key))
                continue;
            sanitized.Widgets.Add(new DashboardLayoutWidgetDto
            {
                Key = widget.Key,
                Visible = widget.Visible,
                X = Math.Clamp(widget.X, 0, GridColumns - 1),
                Y = Math.Max(0, widget.Y),
                W = Math.Clamp(widget.W, 3, GridColumns),
                H = Math.Clamp(widget.H, 1, 8)
            });
        }

        return sanitized;
    }

    private static string[] WidgetOrderFor(string position)
    {
        bool Mentions(string word) => position.Contains(word, StringComparison.OrdinalIgnoreCase);

        if (Mentions("analyst"))
            return AnalystOrder;
        if (Mentions("owner") || Mentions("manager") || position.Equals("cto", StringComparison.OrdinalIgnoreCase))
            return LeadOrder;
        if (Mentions("developer") || Mentions("devops"))
            return DeveloperOrder;
        return MemberOrder;
    }

    private static (int Width, int Height) DefaultSize(string widgetKey) => widgetKey switch
    {
        "personal-summary" => (GridColumns, 2),
        "team-weekly" => (GridColumns, 6),
        "my-work" or "delivery-rhythm" => (GridColumns / 2, 4),
        _ => (GridColumns / 2, 3)
    };
}
