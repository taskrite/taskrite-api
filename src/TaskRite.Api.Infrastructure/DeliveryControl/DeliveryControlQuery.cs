using System.Data.Common;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

public static class DeliveryControlQuery
{
    private const int StaleAfterDays = 7;

    public static async Task<DeliveryControlResponse> ExecuteAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, int[] departmentIds,
        IReadOnlyDictionary<string, SupportTicketSlaPolicy> policies, DeliveryControlRequest request, DateTime now, InstallationTimeZone timeZone, IReadOnlyList<string> departments, CancellationToken cancellationToken, bool followUps = false)
    {
        request.Validate();
        var taskPage = Math.Max(1, request.TaskPage);
        var ticketPage = Math.Max(1, request.TicketPage);
        var taskSize = Math.Clamp(request.TaskPageSize, 10, 50);
        var ticketSize = Math.Clamp(request.TicketPageSize, 10, 50);
        var canReadTasks = await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, cancellationToken, transaction);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(DeliveryControlSql.Batch(connection.Dialect()), new
        {
            ProductId = productId,
            UserId = userId,
            DepartmentIds = JsonSerializer.Serialize(departmentIds),
            Policies = JsonSerializer.Serialize(policies.Values),
            Now = now,
            // A due date is a calendar date, not a stored moment.
            LocalNow = timeZone.FromStored(now),
            Window = request.DueWindowDays,
            StaleDays = StaleAfterDays,
            CanReadTasks = canReadTasks,
            Followups = followUps,
            Priority = Filter(request.Priority),
            Risk = Filter(request.Risk),
            Status = Filter(request.Status),
            Search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim().ToLowerInvariant(),
            WorkType = Filter(request.WorkType),
            Signal = Filter(request.Signal),
            QuickView = Filter(request.QuickView),
            request.DepartmentId,
            Offset = (long)(request.Page - 1) * request.PageSize,
            Size = request.PageSize,
            TaskOffset = (long)(taskPage - 1) * taskSize,
            TicketOffset = (long)(ticketPage - 1) * ticketSize,
            TaskSize = taskSize,
            TicketSize = ticketSize
        }, transaction, commandTimeout: 60, cancellationToken: cancellationToken));

        // The reads follow the order of the result sets in the batch.
        var metrics = (await results.ReadAsync<MetricRow>()).ToDictionary(row => row.Name, row => new DeliveryMetric { Tasks = row.Tasks, Tickets = row.Tickets });
        var totals = await results.ReadSingleAsync<Totals>();
        var items = await ReadItemsAsync(results);
        var attention = await ReadItemsAsync(results);
        var tasks = await ReadItemsAsync(results);
        var tickets = await ReadItemsAsync(results);

        var summary = Summarize(metrics);
        return new()
        {
            Summary = summary,
            EvaluatedAt = now,
            Capabilities = new() { FollowUps = followUps },
            Health = HealthOf(summary),
            Items = Page(items, request.Page, request.PageSize, totals.TotalCount),
            Attention = attention,
            Tasks = Page(tasks, taskPage, taskSize, totals.TaskCount),
            Tickets = Page(tickets, ticketPage, ticketSize, totals.TicketCount),
            Departments = departments
        };
    }

    /// <summary>The lower-case filter value, or null when the client did not filter.</summary>
    private static string? Filter(string? text)
        => string.IsNullOrWhiteSpace(text) || text.Equals("all", StringComparison.OrdinalIgnoreCase) ? null : text.Trim().ToLowerInvariant();

    private static async Task<DeliveryControlItem[]> ReadItemsAsync(SqlMapper.GridReader results)
    {
        var items = (await results.ReadAsync<DeliveryControlItem>()).ToArray();
        foreach (var item in items)
            item.Signals = JsonSerializer.Deserialize<string[]>(item.SignalsJson) ?? [];
        return items;
    }

    private static DeliveryControlSummary Summarize(IReadOnlyDictionary<string, DeliveryMetric> metrics)
    {
        DeliveryMetric Metric(string name) => metrics.GetValueOrDefault(name) ?? new();
        var summary = new DeliveryControlSummary
        {
            ActiveWork = Metric("activeWork"),
            AtRisk = Metric("atRisk"),
            DueSoon = Metric("dueSoon"),
            Overdue = Metric("overdue"),
            Blocked = Metric("blocked"),
            Delayed = Metric("delayed"),
            NeedsReview = Metric("needsReview"),
            Stale = Metric("stale"),
            SlaAtRisk = Metric("slaAtRisk").Tickets,
            UnassignedCriticalWork = Metric("unassignedCriticalWork").Total
        };
        summary.OverdueTasks = summary.Overdue.Tasks;
        summary.DueSoonTasks = summary.DueSoon.Tasks;
        summary.SlaBreached = summary.Overdue.Tickets;
        return summary;
    }

    private static string HealthOf(DeliveryControlSummary summary)
    {
        if (summary.Overdue.Total > 0)
            return "Critical";
        var needsAttention = summary.AtRisk.Total > 0 || summary.NeedsReview.Total > 0 || summary.DueSoon.Total > 0 || summary.Stale.Total > 0;
        return needsAttention ? "Attention Required" : "Healthy";
    }

    private static PagedDeliveryItems Page(DeliveryControlItem[] items, int page, int size, int total) => new()
    {
        Items = items,
        PageNumber = page,
        PageSize = size,
        TotalCount = total,
        TotalPages = Math.Max(1, (int)Math.Ceiling(total / (double)size))
    };

    private sealed class MetricRow
    {
        public string Name { get; set; } = "";
        public int Tasks { get; set; }
        public int Tickets { get; set; }
    }

    private sealed class Totals
    {
        public int TotalCount { get; set; }
        public int TaskCount { get; set; }
        public int TicketCount { get; set; }
    }
}
