using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportTickets;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportQueueTests
{
    private static readonly DateTime Created = new(2026, 11, 16, 10, 0, 0);

    private static readonly IReadOnlyDictionary<string, SupportTicketSlaPolicy> Policies = new Dictionary<string, SupportTicketSlaPolicy>
    { ["medium"] = new() { FirstResponseMinutes = 60, ResolutionMinutes = 240 } };

    [Theory]
    [InlineData("resolved")]
    [InlineData("closed")]
    [InlineData("completed")]
    public void Terminal_breach_is_historical_and_durations_freeze_at_actual_events(string status)
    {
        var sla = TicketSlaCalculator.Calculate(Created, Created.AddMinutes(300), status, "medium", Created.AddMinutes(90), Policies, Created.AddDays(10));
        Assert.Equal("breached", sla.status);
        Assert.True(sla.isHistoricalBreach);
        Assert.False(sla.isActiveRisk);
        Assert.Equal(30, sla.firstResponseOverdueMinutes);
        Assert.Equal(60, sla.resolutionOverdueMinutes);
        Assert.Null(sla.firstResponseRemainingMinutes);
        Assert.Null(sla.resolutionRemainingMinutes);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Deadline_equality_is_met_and_subminute_overdue_is_visible(long ticks, bool breached)
    {
        var sla = TicketSlaCalculator.Calculate(Created, null, "open", "medium", null, Policies, Created.AddMinutes(60).AddTicks(ticks));
        Assert.Equal(breached, sla.firstResponseBreached);
        Assert.Equal(breached ? 1 : 0, sla.firstResponseOverdueMinutes);
        Assert.True(sla.resolutionRemainingMinutes > 0);
    }

    [Fact]
    public void Clamped_legacy_remaining_does_not_hide_actual_overdue()
    {
        var sla = TicketSlaCalculator.Calculate(Created, null, "open", "medium", null, Policies, Created.AddMinutes(330));
        Assert.Equal(0, sla.remainingMinutes);
        Assert.Equal(90, sla.resolutionOverdueMinutes);
        Assert.True(sla.isActiveRisk);
        Assert.False(sla.isHistoricalBreach);
    }

    [Fact]
    public void Missing_terminal_timestamp_does_not_invent_a_completion_duration()
    {
        var sla = TicketSlaCalculator.Calculate(Created, null, "closed", "medium", null, Policies, Created.AddDays(2));
        Assert.Null(sla.resolutionOverdueMinutes);
        Assert.Null(sla.firstResponseOverdueMinutes);
        Assert.False(sla.isActiveRisk);
    }

    [Theory]
    [InlineData(DatabaseProvider.SqlServer, "INTO #SupportQueue", "FROM #SupportQueue q")]
    [InlineData(DatabaseProvider.PostgreSql, "INTO TEMPORARY SupportQueue", "FROM SupportQueue q")]
    public void Summary_and_page_share_one_materialization_with_bound_search_and_allowlisted_order(DatabaseProvider provider, string materialization, string reading)
    {
        var parameters = new DynamicParameters();
        var sql = SupportTicketQueueSql.Build(
            SqlDialect.For(provider),
            new() { Search = "%_[malicious'", Sort = "DROP TABLE Tickets", Scope = "sla-at-risk", Now = Created, TodayStart = Created.Date, TodayEnd = Created.Date.AddDays(1) },
            "WHERE st.Product_ID=@ProductId AND authorized=1", parameters);
        Assert.Contains("WHERE st.Product_ID=@ProductId AND authorized=1", sql);
        Assert.Contains(materialization, sql);
        Assert.Equal(2, sql.Split(reading).Length - 1);
        Assert.Contains("q.ActiveRisk=1", sql);
        Assert.Contains("OFFSET @Offset ROWS FETCH NEXT @PageSize", sql);
        Assert.DoesNotContain("DROP TABLE Tickets", sql);
        Assert.DoesNotContain("malicious'", sql);
        Assert.Equal("%~%~_~[malicious'%", parameters.Get<string>("Search"));
        Assert.Equal(Created.Date, parameters.Get<DateTime>("TodayStart"));
        Assert.Equal(Created.Date.AddDays(1), parameters.Get<DateTime>("TodayEnd"));
        Assert.Contains("IsActive=1 AND", sql);
        Assert.Contains("Completed_At<@TodayEnd", sql);
        Assert.Contains("FirstMinutes/4", sql);
        Assert.Contains("ProgressAtRisk=1", sql);
        Assert.Contains("%2=0 AND Endpoint>=", sql); // Ties-to-even without truncating datetime2 ticks.
        Assert.Equal(SupportTicketQueueSql.ScopePredicate("my-tickets"), SupportTicketQueueSql.ScopePredicate(" MY-TICKETS "));
        Assert.Equal(SupportTicketQueueSql.OrderBy("sla-risk"), SupportTicketQueueSql.OrderBy(" SLA-RISK "));
    }

    [Fact]
    public async Task Unauthorized_product_does_not_read_departments_tickets_or_summary()
    {
        var current = RemediationProxy.Stub<ICurrentUserService>((n, _) => n == "get_IsAuthenticated" ? true : n == "get_UserId" ? 7 : throw new InvalidOperationException(n));
        var access = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(false));
        var repository = RemediationProxy.Stub<ISupportTicketListRepository>((_, _) => throw new InvalidOperationException("must not query"));
        var result = await new SupportTicketListService(current, access, repository, InstallationTimeZone.Utc).ListAsync(99, new() { Mode = SupportTicketListMode.Scoped });
        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Forbidden_department_cannot_obtain_aggregate()
    {
        var service = Service([2], (_, _) => throw new InvalidOperationException("must not read list/policy"));
        var result = await service.ListAsync(10, new() { Mode = SupportTicketListMode.Scoped, DepartmentId = 999 });
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Empty_department_scope_returns_zero_summary_without_ticket_queries()
    {
        var result = await Service([], (_, _) => throw new InvalidOperationException("must not read list/policy"))
            .ListAsync(10, new() { Mode = SupportTicketListMode.Scoped });
        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value!.Summary);
        Assert.Equal(0, result.Value.Summary!.Open);
        Assert.Empty(result.Value.Tickets);
    }

    [Fact]
    public async Task Query_keeps_identity_search_sort_and_server_total_independent_of_page_length()
    {
        SupportTicketListQuery? captured = null;
        var service = Service([2, 3], (name, args) => name switch
        {
            "GetSlaPoliciesAsync" => Task.FromResult(Policies),
            "ListAsync" => Capture((SupportTicketListQuery)args![1]!),
            _ => throw new InvalidOperationException(name)
        });
        Task<SupportTicketListResult> Capture(SupportTicketListQuery q)
        {
            captured = q;
            return Task.FromResult(new SupportTicketListResult
            {
                Tickets = [],
                TotalCount = 137,
                Summary = new() { Open = 500, TotalCount = 900 },
                Page = q.Page,
                PageSize = q.PageSize
            });
        }
        var result = await service.ListAsync(
            10,
            new() { Mode = SupportTicketListMode.Scoped, Scope = "assigned-to-me", Search = " Finance ", Sort = "highest-priority", Page = 3, PageSize = 20 });
        Assert.Equal(137, result.Value!.TotalCount);
        Assert.Equal(500, result.Value.Summary!.Open);
        Assert.Empty(result.Value.Tickets);
        Assert.Equal(7, captured!.UserId);
        Assert.Equal(new[] { 2, 3 }, captured.DepartmentIds);
        Assert.Equal(3, captured.Page);
        Assert.Equal("Finance", captured.Search);
        Assert.Equal("assigned-to-me", captured.Scope);
        Assert.Equal("highest-priority", captured.Sort);
        Assert.Same(Policies, captured.Policies);
    }

    private static SupportTicketListService Service(int[] departments, Func<string, object?[]?, object?> handler)
    {
        var current = RemediationProxy.Stub<ICurrentUserService>((n, _) => n == "get_IsAuthenticated" ? true : n == "get_UserId" ? 7 : throw new InvalidOperationException(n));
        var access = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true));
        var repository = RemediationProxy.Stub<ISupportTicketListRepository>((name, args) => name == "GetUserDepartmentsAsync"
            ? Task.FromResult<IReadOnlyCollection<int>>(departments) : handler(name, args));
        return new(current, access, repository, InstallationTimeZone.Utc);
    }
}
