using System.Data.Common;
using System.Globalization;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Dashboard.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Dashboard;

/// <summary>
/// Runs <see cref="DashboardStatsSql.Batch"/> and maps its result sets. Every Read method below consumes the
/// result sets of the SQL section with the same name, so both must keep the same order.
/// </summary>
internal static class DashboardStatsReader
{
    private const int CommandTimeoutSeconds = 20;

    internal static async Task<DashboardStatsDto> ReadAsync(
        DbConnection connection, int productId, int userId, DashboardQuery query, DashboardAccessSnapshot access, InstallationTimeZone timeZone, CancellationToken cancellationToken)
    {
        if (!access.ProductAccessible || !access.CanSelect(query.DepartmentId))
            throw new UnauthorizedAccessException();
        // Every metric follows the clock of the database, not the one of the application's host.
        var databaseNow = await connection.ExecuteScalarAsync<DateTimeOffset>(new CommandDefinition(
            "SELECT SYSDATETIMEOFFSET()", cancellationToken: cancellationToken));
        var period = DashboardPeriod.Resolve(query.Period, timeZone.FromUtc(databaseNow.UtcDateTime));
        var scope = await ReadScopeAsync(connection, productId, userId, query, access, cancellationToken);

        using var reader = await connection.QueryMultipleAsync(new CommandDefinition(
            DashboardStatsSql.Batch(connection.Dialect()),
            Parameters(productId, userId, query, access, scope, period, timeZone, connection.Dialect()),
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken));
        var stats = await reader.ReadSingleAsync<DashboardStatsDto>();
        await ReadTaskOverviewAsync(reader, stats, period);
        await ReadTicketsAndAttentionAsync(reader, stats);
        await ReadTeamAndDepartmentsAsync(reader, stats);
        await ReadRecentActivityAsync(reader, stats, userId);
        await ReadHoursAndSlaAsync(reader, stats);
        await ReadPersonalWorkAsync(reader, stats, access);
        await ReadActiveSprintsAsync(reader, stats, scope);
        await ReadTeamWeeklyAsync(reader, stats, scope, period);
        await ReadFirstResponseAsync(reader, stats);
        AddDerivedFigures(stats);
        stats.Capabilities = access.Capabilities;
        stats.RangeStart = period.Start.ToString("yyyy-MM-dd");
        stats.RangeEnd = period.RangeEnd.AddDays(-1).ToString("yyyy-MM-dd");
        stats.DataTimeZone = timeZone.Id;
        return stats;
    }

    private static async Task<Scope> ReadScopeAsync(
        DbConnection connection, int productId, int userId, DashboardQuery query, DashboardAccessSnapshot access, CancellationToken cancellationToken)
    {
        var parameters = new { ProductId = productId, UserId = userId, query.DepartmentId, access.TaskRead, access.TeamRead, AllowedRoles = TaskAccessPolicy.ScopedReadRoles };
        var row = await connection.QuerySingleAsync<ScopeRow>(new CommandDefinition(DashboardStatsSql.Scope, parameters, cancellationToken: cancellationToken));
        if (row.TeamScope)
        {
            return query.DepartmentId is int selected
                ? new(row.TaskRead, true, "department", "product", [selected], [])
                : new(row.TaskRead, true, "product", "product", [], []);
        }
        var managed = (await connection.QueryAsync<int>(new CommandDefinition(DashboardStatsSql.LeadDepartments, parameters, cancellationToken: cancellationToken))).ToArray();
        return managed.Length > 0
            ? new(row.TaskRead, false, "department", "department", managed, managed)
            : new(row.TaskRead, false, "self", "none", [], []);
    }

    private static object Parameters(int productId, int userId, DashboardQuery query, DashboardAccessSnapshot access, Scope scope, DashboardPeriod period, InstallationTimeZone timeZone, SqlDialect dialect) => new
    {
        ProductId = productId,
        UserId = userId,
        scope.TaskRead,
        scope.TeamScope,
        scope.ActivityScope,
        scope.WeeklyScope,
        scope.ActivityDepartments,
        scope.LeadDepartments,
        ClockworkRead = access.ClockworkRead,
        DepartmentId = query.DepartmentId,
        Start = period.Start,
        End = period.Tomorrow,
        UpcomingEnd = period.Tomorrow.AddDays(7),
        RangeEnd = period.RangeEnd,
        WeeksStart = period.TeamWeeksStart,
        Today = period.Today,
        StartAt = timeZone.ToStored(period.Start),
        EndAt = timeZone.ToStored(period.Tomorrow),
        RangeEndAt = timeZone.ToStored(period.RangeEnd),
        WeeksStartAt = timeZone.ToStored(period.TeamWeeksStart),
        WeeksEndAt = timeZone.ToStored(period.TeamWeeksEnd),
        TimeZone = InstallationSqlTime.Name(dialect, timeZone),
        AllowedRoles = TaskAccessPolicy.ScopedReadRoles
    };

    // The first row of the section is the DashboardStatsDto itself, read by the caller.
    private static async Task ReadTaskOverviewAsync(SqlMapper.GridReader reader, DashboardStatsDto stats, DashboardPeriod period)
    {
        var statuses = (await reader.ReadAsync<StatusRow>()).ToList();
        stats.TaskStatusData = statuses.Where(row => row.InPeriod > 0).Select(row => StatusItem(row.Status, row.InPeriod)).ToList();
        stats.MyWorkStatusData = statuses.Where(row => row.Status != "done").Select(row => StatusItem(row.Status, row.Total)).ToList();

        var activityByDay = (await reader.ReadAsync<DayRow>()).ToLookup(row => row.Date.Date);
        for (var day = period.Start; day < period.RangeEnd; day = day.AddDays(1))
        {
            stats.WeeklyProgressData.Add(new()
            {
                Date = day,
                Day = day.ToString("dd MMM", CultureInfo.InvariantCulture),
                Created = activityByDay[day].Sum(row => row.Created),
                Completed = activityByDay[day].Sum(row => row.Completed)
            });
        }
        stats.OpenTasks = (await reader.ReadAsync<OpenTaskItem>()).ToList();
    }

    private static TaskStatusItem StatusItem(string status, int count) => new() { Name = status, Value = count, Color = StatusColor(status) };

    private static string StatusColor(string status) => status switch
    {
        "done" => "#10b981",
        "inprogress" or "review" => "#2563eb",
        _ => "#94a3b8"
    };

    private static async Task ReadTicketsAndAttentionAsync(SqlMapper.GridReader reader, DashboardStatsDto stats)
    {
        var inbox = await reader.ReadSingleAsync<InboxRow>();
        stats.OpenSupportTickets = inbox.OpenSupportTickets;
        stats.CriticalTickets = inbox.CriticalTickets;
        stats.SupportTickets = (await reader.ReadAsync<SupportTicketItem>()).ToList();
        stats.AttentionSummary = await reader.ReadSingleAsync<AttentionSummaryDto>();
        stats.AttentionSummary.UnassignedTickets = inbox.UnassignedTickets;
    }

    private static async Task ReadTeamAndDepartmentsAsync(SqlMapper.GridReader reader, DashboardStatsDto stats)
    {
        stats.TeamPerformanceData = (await reader.ReadAsync<TeamPerformanceItem>()).ToList();
        stats.DepartmentBreakdown = (await reader.ReadAsync<DashboardDepartmentInsight>()).ToList();
    }

    private static async Task ReadRecentActivityAsync(SqlMapper.GridReader reader, DashboardStatsDto stats, int userId)
    {
        stats.RecentActivities = (await reader.ReadAsync<DashboardRecentActivityItem>()).ToList();
        foreach (var item in stats.RecentActivities)
        {
            item.IsSelf = item.ActorUserId == userId;
            item.OccurredAt = TurkeyTime.ToOffset(item.OccurredAt).UtcDateTime;
        }
    }

    private static async Task ReadHoursAndSlaAsync(SqlMapper.GridReader reader, DashboardStatsDto stats)
    {
        stats.TotalHours = await reader.ReadSingleAsync<decimal>();
        var sla = await reader.ReadSingleAsync<SlaRow>();
        stats.SLAObservationCount = sla.Observations;
        stats.SLAComplianceRate = sla.Compliance;
    }

    private static async Task ReadPersonalWorkAsync(SqlMapper.GridReader reader, DashboardStatsDto stats, DashboardAccessSnapshot access)
    {
        var personal = await reader.ReadSingleAsync<DashboardPersonalWorkDto>();
        stats.PersonalWork = access.TaskRead ? personal : null;
        stats.MyTasks = (await reader.ReadAsync<DashboardPersonalTaskDto>()).ToList();
    }

    private static async Task ReadActiveSprintsAsync(SqlMapper.GridReader reader, DashboardStatsDto stats, Scope scope)
    {
        stats.ActiveSprints = (await reader.ReadAsync<DashboardActiveSprintDto>()).ToList();
        stats.SprintDataAvailable = scope.TaskRead;
    }

    private static async Task ReadTeamWeeklyAsync(SqlMapper.GridReader reader, DashboardStatsDto stats, Scope scope, DashboardPeriod period)
    {
        stats.ActivityScope = scope.ActivityScope;
        var completedByWeek = (await reader.ReadAsync<WeekCountRow>()).ToDictionary(week => week.WeekIndex, week => week.Count);
        var resolvedByWeek = (await reader.ReadAsync<WeekCountRow>()).ToDictionary(week => week.WeekIndex, week => week.Count);
        var members = (await reader.ReadAsync<DashboardTeamMemberStatsDto>()).ToList();
        var averageResolution = await reader.ReadSingleAsync<decimal?>();
        if (scope.WeeklyScope is not ("product" or "department"))
            return;

        stats.TeamWeekly = new()
        {
            AverageResolutionMinutes = averageResolution,
            Members = members,
            Weeks = Enumerable.Range(0, DashboardPeriod.TeamWeekCount).Select(index => new DashboardTeamWeekDto
            {
                WeekStart = period.TeamWeeksStart.AddDays(7 * index).ToString("yyyy-MM-dd"),
                CompletedTasks = completedByWeek.GetValueOrDefault(index),
                ResolvedTickets = resolvedByWeek.GetValueOrDefault(index)
            }).ToList()
        };
    }

    private static async Task ReadFirstResponseAsync(SqlMapper.GridReader reader, DashboardStatsDto stats)
    {
        var firstResponse = await reader.ReadSingleAsync<FirstResponseRow>();
        stats.FirstResponseObservationCount = firstResponse.Observations;
        stats.AverageFirstResponseMinutes = firstResponse.Observations > 0 ? firstResponse.Minutes : null;
    }

    private static void AddDerivedFigures(DashboardStatsDto stats)
    {
        stats.TotalTasks = stats.WeeklyTotalTasks;
        stats.CompletedTasks = stats.WeeklyCompletedTasks;
        stats.TotalTodos = stats.TotalTasks;
        stats.CompletedTodos = stats.CompletedTasks;
        stats.CompletionRate = stats.TotalTasks > 0 ? (int)Math.Round(100d * stats.CompletedTasks / stats.TotalTasks) : 0;
        stats.TaskCompletionRate = stats.CompletionRate;
        stats.AwaitingActionCount = stats.AttentionSummary.DueTodayTasks + stats.AttentionSummary.OverdueTasks;
        stats.TeamMembers = stats.TeamPerformanceData.Count;
    }

    /// <summary>What the batch may show, decided by the database and not by the access snapshot alone.</summary>
    /// <param name="ActivityDepartments">The members of these departments count for the "department" scopes.</param>
    private sealed record Scope(bool TaskRead, bool TeamScope, string ActivityScope, string WeeklyScope, int[] ActivityDepartments, int[] LeadDepartments);

    private sealed class ScopeRow
    {
        public bool TaskRead { get; set; }
        public bool TeamScope { get; set; }
    }

    private sealed class WeekCountRow
    {
        public int WeekIndex { get; set; }
        public int Count { get; set; }
    }

    private sealed class FirstResponseRow
    {
        public int Observations { get; set; }
        public decimal? Minutes { get; set; }
    }

    private sealed class SlaRow
    {
        public int Observations { get; set; }
        public decimal Compliance { get; set; }
    }

    private sealed class StatusRow
    {
        public string Status { get; set; } = string.Empty;
        public int InPeriod { get; set; }
        public int Total { get; set; }
    }

    private sealed class DayRow
    {
        public DateTime Date { get; set; }
        public int Created { get; set; }
        public int Completed { get; set; }
    }

    private sealed class InboxRow
    {
        public int OpenSupportTickets { get; set; }
        public int CriticalTickets { get; set; }
        public int UnassignedTickets { get; set; }
    }
}
