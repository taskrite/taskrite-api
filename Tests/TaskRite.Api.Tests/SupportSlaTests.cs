using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.DeliveryControl;
using TaskRite.Api.Infrastructure.SupportTickets;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportSlaTests
{
    private static readonly DateTime Created = new(2026, 11, 5, 10, 0, 0, DateTimeKind.Unspecified);

    private static readonly Dictionary<string, SupportTicketSlaPolicy> Policies = new()
    { ["medium"] = new() { FirstResponseMinutes = 60, ResolutionMinutes = 240 } };

    [Theory]
    [InlineData(59, false)]
    [InlineData(60, false)]
    [InlineData(61, true)]
    public void First_actual_operational_timestamp_determines_breach(int minutes, bool breached)
    {
        var sla = TicketSlaCalculator.Calculate(Created, null, "open", "medium", Created.AddMinutes(minutes), Policies, Created.AddMinutes(180));
        Assert.True(sla.hasFirstResponse);
        Assert.Equal(breached, sla.firstResponseBreached);
        Assert.False(sla.resolutionBreached);
    }

    [Theory]
    [InlineData(59, false)]
    [InlineData(60, false)]
    [InlineData(61, true)]
    public void No_eligible_reply_is_pending_until_deadline_passes(int minutes, bool breached)
    {
        var sla = TicketSlaCalculator.Calculate(Created, null, "open", "medium", null, Policies, Created.AddMinutes(minutes));
        Assert.False(sla.hasFirstResponse);
        Assert.Equal(breached, sla.firstResponseBreached);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("in-progress")]
    [InlineData("resolved")]
    [InlineData("closed")]
    [InlineData("reopened")]
    [InlineData("completed")]
    public void Late_first_reply_survives_close_and_reopen(string status)
    {
        var sla = TicketSlaCalculator.Calculate(Created, Created.AddMinutes(120), status, "medium", Created.AddMinutes(61), Policies, Created.AddMinutes(180));
        Assert.True(sla.firstResponseBreached);
        Assert.False(sla.resolutionBreached);
        Assert.Equal("breached", sla.status);
    }

    [Fact]
    public void Resolution_breach_is_independent_of_timely_first_reply()
    {
        var sla = TicketSlaCalculator.Calculate(Created, Created.AddMinutes(241), "closed", "medium", Created.AddMinutes(30), Policies, Created.AddDays(1));
        Assert.False(sla.firstResponseBreached);
        Assert.True(sla.resolutionBreached);
    }

    [Fact]
    public void Closed_ticket_without_reply_uses_completion_boundary()
    {
        var sla = TicketSlaCalculator.Calculate(Created, Created.AddMinutes(30), "closed", "medium", null, Policies, Created.AddDays(1));
        Assert.False(sla.firstResponseBreached);
        Assert.False(sla.hasFirstResponse);
    }

    [Fact]
    public void Corrupt_legacy_response_before_creation_is_not_invented_as_success()
    {
        var sla = TicketSlaCalculator.Calculate(Created, null, "open", "medium", Created.AddMinutes(-1), Policies, Created.AddHours(2));
        Assert.False(sla.hasFirstResponse);
        Assert.True(sla.firstResponseBreached);
    }

    [Fact]
    public void Utc_and_Turkey_representations_of_an_instant_preserve_sla_result()
    {
        var utc = new DateTimeOffset(2026, 11, 5, 7, 0, 0, TimeSpan.Zero);
        var tr = TurkeyTime.ToOffset(utc.UtcDateTime).ToOffset(TimeSpan.FromHours(3));
        Assert.Equal(Created, tr.DateTime);
        var a = TicketSlaCalculator.Calculate(tr.DateTime, null, "open", "medium", tr.AddMinutes(61).DateTime, Policies, tr.AddHours(2).DateTime);
        Assert.True(a.firstResponseBreached);
    }

    [Fact]
    public void Delivery_uses_same_eligibility_projection_and_late_reply_boundary()
    {
        Assert.Contains(InteractiveTicketSlaSql.FirstResponseAt, DeliveryControlSql.Batch(SqlDialect.SqlServer));
        Assert.Contains(
            "CASE WHEN FirstMinutes>0 AND ResolutionMinutes>0 THEN DATEADD(minute,FirstMinutes,Created_At) END FirstResponseDueAt",
            DeliveryControlSql.Batch(SqlDialect.SqlServer));
        Assert.Contains(
            "WHEN FirstResponseDueAt IS NULL THEN NULL WHEN COALESCE(FirstResponseAt,@Now)>FirstResponseDueAt THEN 1 ELSE 0",
            DeliveryControlSql.Batch(SqlDialect.SqlServer));
        Assert.Contains("WHEN ResolutionDueAt IS NULL THEN NULL WHEN @Now>ResolutionDueAt THEN 1 ELSE 0", DeliveryControlSql.Batch(SqlDialect.SqlServer));
        Assert.Contains("r.Created_At>=st.Created_At", InteractiveTicketSlaSql.FirstResponseAt);
        Assert.Contains("h.Action_Type='response_added'", InteractiveTicketSlaSql.FirstResponseAt);
        Assert.Contains("r.Created_By<>st.Created_By", InteractiveTicketSlaSql.FirstResponseAt);
        Assert.Contains("h.Field_Changed='public_agent_response'", InteractiveTicketSlaSql.FirstResponseAt);
        Assert.DoesNotContain("r.Is_Deleted=0", InteractiveTicketSlaSql.FirstResponseAt);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Reply_boundary_is_strict_even_below_one_minute(long ticks, bool breached)
    {
        var reply = Created.AddMinutes(60).AddTicks(ticks);
        var result = TicketSlaCalculator.Calculate(Created, null, "open", "medium", reply, Policies, Created.AddHours(3));
        Assert.True(result.hasFirstResponse);
        Assert.Equal(Created.AddMinutes(60), result.firstResponseDueAt);
        Assert.Equal(breached, result.firstResponseBreached);
        Assert.False(result.resolutionBreached);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Pending_reply_and_resolution_use_strict_deadline_boundaries(long ticks, bool breached)
    {
        var pending = TicketSlaCalculator.Calculate(Created, null, "open", "medium", null, Policies, Created.AddMinutes(60).AddTicks(ticks));
        Assert.False(pending.hasFirstResponse);
        Assert.Equal(breached, pending.firstResponseBreached);
        var resolved = TicketSlaCalculator.Calculate(Created, Created.AddMinutes(240).AddTicks(ticks), "resolved", "medium", Created.AddMinutes(30), Policies, Created.AddDays(3));
        Assert.False(resolved.firstResponseBreached);
        Assert.Equal(breached, resolved.resolutionBreached);
    }

    [Theory]
    [InlineData("requester")]
    [InlineData("internal_note")]
    [InlineData("system")]
    [InlineData("automated")]
    [InlineData("customer_portal")]
    public async Task Visible_non_operational_messages_do_not_satisfy_detail_sla(string kind)
    {
        var current = RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_IsAuthenticated"
            ? true
            : name == "get_UserId" ? 7 : throw new InvalidOperationException(name));
        var product = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true));
        var repository = RemediationProxy.Stub<ISupportTicketDetailRepository>((name, _) => name switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetTicketAsync" => Task.FromResult<SupportTicketDetailDto?>(new() { createdAt = Created, status = "open", priority = "medium" }),
            "GetResponsesAsync" => Task.FromResult<IReadOnlyCollection<TicketResponseDto>>([new()
            {
                origin = kind,
                isAutomated = kind is "system" or "automated",
                author = new() { id = 7 },
                createdAt = Created.AddMinutes(30)
            }]),
            "GetAttachmentsAsync" => Task.FromResult<IReadOnlyCollection<TicketAttachmentDto>>([]),
            "GetLinkedTasksAsync" => Task.FromResult<IReadOnlyCollection<LinkedTaskDto>>([]),
            "GetSlaPoliciesAsync" => Task.FromResult<IReadOnlyDictionary<string, SupportTicketSlaPolicy>>(Policies),
            _ => throw new InvalidOperationException(name)
        });
        var result = await new SupportTicketDetailService(current, product, repository, null!).GetDetailAsync(10, 20);
        Assert.True(result.Succeeded);
        Assert.False(result.Value!.Ticket.sla!.hasFirstResponse);
    }

    [Fact]
    public async Task List_and_detail_use_the_same_operational_timestamp_not_raw_response_count()
    {
        var created = TurkeyTime.Now.AddDays(-2);
        var responseAt = created.AddMinutes(61);
        var current = RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_IsAuthenticated"
            ? true
            : name == "get_UserId" ? 7 : throw new InvalidOperationException(name));
        var product = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true));
        var listRepo = RemediationProxy.Stub<ISupportTicketListRepository>((name, _) => name switch
        {
            "GetUserDepartmentsAsync" => Task.FromResult<IReadOnlyCollection<int>>([100]),
            "ListAsync" => Task.FromResult(new SupportTicketListResult
            {
                Tickets = [new() { id = 99, createdAt = created, status = "open", priority = "medium", responseCount = 10, FirstOperationalResponseAt = responseAt }]
            }),
            "GetSlaPoliciesAsync" => Task.FromResult<IReadOnlyDictionary<string, SupportTicketSlaPolicy>>(Policies),
            _ => throw new InvalidOperationException(name)
        });
        var detailRepo = RemediationProxy.Stub<ISupportTicketDetailRepository>((name, _) => name switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetTicketAsync" => Task.FromResult<SupportTicketDetailDto?>(new()
            {
                id = 99,
                createdAt = created,
                status = "open",
                priority = "medium",
                FirstOperationalResponseAt = responseAt
            }),
            "GetResponsesAsync" => Task.FromResult<IReadOnlyCollection<TicketResponseDto>>([]),
            "GetAttachmentsAsync" => Task.FromResult<IReadOnlyCollection<TicketAttachmentDto>>([]),
            "GetLinkedTasksAsync" => Task.FromResult<IReadOnlyCollection<LinkedTaskDto>>([]),
            "GetSlaPoliciesAsync" => Task.FromResult<IReadOnlyDictionary<string, SupportTicketSlaPolicy>>(Policies),
            _ => throw new InvalidOperationException(name)
        });
        var list = await new SupportTicketListService(current, product, listRepo, InstallationTimeZone.Utc).ListAsync(10, new());
        var detail = await new SupportTicketDetailService(current, product, detailRepo, null!).GetDetailAsync(10, 99);
        var a = Assert.Single(list.Value!.Tickets).sla!;
        var b = detail.Value!.Ticket.sla!;
        Assert.True(a.hasFirstResponse);
        Assert.True(a.firstResponseBreached);
        Assert.Equal(a.firstResponseBreached, b.firstResponseBreached);
        Assert.Equal(a.resolutionBreached, b.resolutionBreached);
        Assert.Equal(a.status, b.status);
        Assert.Equal(a.firstResponseDueAt, b.firstResponseDueAt);
    }
}
