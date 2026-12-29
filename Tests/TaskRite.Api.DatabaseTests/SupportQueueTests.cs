using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.SupportTickets;

namespace TaskRite.Api.DatabaseTests;

/// <summary>The numbers of the support queue against values worked out by hand.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class SupportQueueTests(TestDatabase test)
{
    private static readonly DateTime Now = new(2026, 5, 4, 12, 0, 0);

    private sealed record Queue(int ProductId, int Requester, int Agent, int Department)
    {
        public SupportTicketListQuery Query(string scope = "all-tickets", string sort = "newest-created", string search = "", int page = 1, int pageSize = 50,
            IReadOnlyDictionary<string, SupportTicketSlaPolicy>? policies = null) => new()
            {
                Mode = SupportTicketListMode.Scoped,
                UserId = Agent,
                DepartmentIds = [Department],
                Now = Now,
                TodayStart = Now.Date,
                TodayEnd = Now.Date.AddDays(1),
                Scope = scope,
                Sort = sort,
                Search = search,
                Page = page,
                PageSize = pageSize,
                Policies = policies ?? new Dictionary<string, SupportTicketSlaPolicy>()
            };
    }

    private async Task<Queue> QueueAsync()
    {
        var product = await test.Data.ProductAsync();
        var requester = await test.Data.NewMemberAsync(product.Id);
        var agent = await test.Data.NewMemberAsync(product.Id);
        var department = await test.Data.DepartmentAsync(product.Id);
        await test.Data.DepartmentMemberAsync(department, agent);
        return new(product.Id, requester, agent, department);
    }

    private Task<int> TicketAsync(
        Queue queue,
        string title,
        double ageMinutes,
        string priority = "medium",
        string status = "open",
        int? assignedTo = null,
        DateTime? completedAt = null)
        => test.Data.SupportTicketAsync(queue.ProductId, queue.Requester, queue.Department, assignedTo, status, priority, Now.AddMinutes(-ageMinutes), completedAt, title);

    private async Task ReplyAsync(int ticketId, int author, DateTime at, bool agent)
    {
        var responseId = await test.Data.InsertAsync(
            """
            INSERT INTO dbo.Support_Ticket_Responses (Ticket_ID, Content, Created_By, Created_At, Is_Deleted)
            VALUES (@ticketId, 'Reply', @author, @at, 0)
            """, new { ticketId, author, at }, "ID");
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_History (Ticket_ID, Action_Type, Field_Changed, New_Value, Actor_User_ID, Created_At)
            VALUES (@ticketId, 'response_added', @field, @value, @author, @at)
            """, new { ticketId, field = agent ? "public_agent_response" : "public_requester_response", value = responseId.ToString(), author, at });
    }

    [Fact]
    public async Task Counts_and_scopes_match_hand_computed_values()
    {
        var queue = await QueueAsync();
        // Default targets, first response / resolution: critical 60/480, high 120/1440, medium 480/4320, low 1440/7200 minutes.
        var fresh = await TicketAsync(queue, "fresh", 10);
        // The first response was due 60 minutes after creation.
        var breached = await TicketAsync(queue, "breached", 61, "critical", assignedTo: queue.Agent);
        // Answered in time, then the requester wrote again.
        var waiting = await TicketAsync(queue, "waiting", 200, "high");
        await ReplyAsync(waiting, queue.Agent, Now.AddMinutes(-150), agent: true);
        await ReplyAsync(waiting, queue.Requester, Now.AddMinutes(-100), agent: false);
        // Answered in time and nothing since.
        var answered = await TicketAsync(queue, "answered", 200, "high");
        await ReplyAsync(answered, queue.Agent, Now.AddMinutes(-150), agent: true);
        // First response is due in 30 minutes, the warning starts 30 minutes ahead (a quarter of 120).
        var firstDueSoon = await TicketAsync(queue, "first due soon", 90, "high");
        var resolvedToday = await TicketAsync(queue, "resolved today", 300, status: "resolved", completedAt: Now.AddMinutes(-5));
        var resolvedBefore = await TicketAsync(queue, "resolved before", 3000, status: "closed", completedAt: Now.Date.AddSeconds(-1));
        var unknownEnd = await TicketAsync(queue, "unknown end", 300, status: "completed");

        var repository = new SupportTicketListRepository(test.Configuration);
        var all = await repository.ListAsync(queue.ProductId, queue.Query());
        var summary = all.Summary!;
        Assert.Equal((8, 5, 4, 2, 1, 1, 1, 7), (summary.TotalCount, summary.Open, summary.AwaitingResponse, summary.SlaAtRisk, summary.UnverifiableSla,
            summary.ResolvedToday, summary.AssignedToMe, summary.Unassigned));
        Assert.Equal(Now, summary.EvaluatedAt);
        Assert.Equal(8, all.TotalCount);

        async Task<List<int>> Ids(string scope) => (await repository.ListAsync(queue.ProductId, queue.Query(scope))).Tickets.Select(ticket => ticket.id).ToList();
        Assert.Equal([breached], await Ids("assigned-to-me"));
        Assert.Equal([breached, firstDueSoon], await Ids("sla-at-risk"));
        Assert.Equal([resolvedToday], await Ids("resolved-today"));
        Assert.Equal([fresh, breached, firstDueSoon, waiting], await Ids("awaiting-my-response"));
        Assert.Equal([fresh, breached, firstDueSoon, answered, waiting], await Ids("open-tickets"));
        Assert.Equal(8, (await Ids("department-tickets")).Count);
        Assert.Equal(7, (await Ids("unassigned")).Count);
        Assert.Empty(await Ids("my-tickets"));

        var row = all.Tickets.Single(ticket => ticket.id == waiting);
        Assert.Equal((2, 0, "Ada Lovelace", Now.AddMinutes(-150)), (row.responseCount, row.attachmentCount, row.createdBy.name, row.FirstOperationalResponseAt!.Value));

        async Task<List<int>> Sorted(string sort) => (await repository.ListAsync(queue.ProductId, queue.Query("open-tickets", sort))).Tickets.Select(ticket => ticket.id).ToList();
        Assert.Equal([breached, firstDueSoon, answered, waiting, fresh], await Sorted("sla-risk"));
        Assert.Equal([breached, firstDueSoon, answered, waiting, fresh], await Sorted("highest-priority"));
        Assert.Equal([waiting, answered, firstDueSoon, breached, fresh], await Sorted("oldest-waiting"));
        Assert.Equal([fresh, breached, firstDueSoon, answered, waiting], await Sorted("recently-updated"));
        Assert.Contains(unknownEnd, await Ids("all-tickets"));
        Assert.Contains(resolvedBefore, await Ids("all-tickets"));
    }

    // Risk begins at 85 percent of the target, counted in minutes rounded half to even.
    [Theory]
    [InlineData(100, 84 * 60 + 29, false)]
    [InlineData(100, 84 * 60 + 30, false)]
    [InlineData(100, 84 * 60 + 31, true)]
    [InlineData(200, 169 * 60 + 29, false)]
    [InlineData(200, 169 * 60 + 30, true)]
    [InlineData(7, 5 * 60 + 29, false)]
    [InlineData(7, 5 * 60 + 30, true)]
    [InlineData(0, 0, true)]
    public async Task Risk_begins_at_the_same_second_as_in_the_calculator(int targetMinutes, int ageSeconds, bool atRisk)
    {
        var queue = await QueueAsync();
        await TicketAsync(queue, "boundary", ageSeconds / 60.0);
        var policies = new Dictionary<string, SupportTicketSlaPolicy>
        {
            ["medium"] = new() { Priority = "medium", FirstResponseMinutes = 100000, ResolutionMinutes = targetMinutes }
        };

        var result = await new SupportTicketListRepository(test.Configuration).ListAsync(queue.ProductId, queue.Query(policies: policies));
        Assert.Equal(atRisk ? 1 : 0, result.Summary!.SlaAtRisk);
        var ticket = Assert.Single(result.Tickets);
        Assert.Equal(atRisk, TicketSlaCalculator.Calculate(ticket.createdAt, null, ticket.status, ticket.priority, null, policies, Now).isActiveRisk);
    }

    [Fact]
    public async Task Queue_agrees_with_the_calculator_for_many_ages()
    {
        var queue = await QueueAsync();
        string[] priorities = ["critical", "high", "medium", "low"];
        for (var i = 0; i < 60; i++)
            await TicketAsync(queue, $"age {i}", i * i * 2.35, priorities[i % 4], i % 7 == 0 ? "resolved" : "open", completedAt: i % 14 == 0 ? Now : null);
        var repository = new SupportTicketListRepository(test.Configuration);
        var all = await repository.ListAsync(queue.ProductId, queue.Query(pageSize: 100));
        bool IsRisk(TicketListItemDto ticket) => TicketSlaCalculator.Calculate(
            ticket.createdAt,
            ticket.completedAt,
            ticket.status,
            ticket.priority,
            ticket.FirstOperationalResponseAt,
            new Dictionary<string, SupportTicketSlaPolicy>(),
            Now).isActiveRisk;
        var expected = all.Tickets.Where(IsRisk).Select(ticket => ticket.id).ToArray();
        Assert.InRange(expected.Length, 10, 50);
        Assert.Equal(expected, (await repository.ListAsync(queue.ProductId, queue.Query("sla-at-risk", pageSize: 100))).Tickets.Select(ticket => ticket.id));
        Assert.Equal(expected.Length, all.Summary!.SlaAtRisk);

        var second = await repository.ListAsync(queue.ProductId, queue.Query(page: 2, pageSize: 25));
        Assert.Equal(all.Tickets.Skip(25).Take(25).Select(ticket => ticket.id), second.Tickets.Select(ticket => ticket.id));
        Assert.Equal(60, second.TotalCount);
    }

    [Fact]
    public async Task Search_takes_wildcards_literally_and_parallel_lists_do_not_disturb_each_other()
    {
        var queue = await QueueAsync();
        var percent = await TicketAsync(queue, "100%_[done]~", 5);
        var plain = await TicketAsync(queue, @"Drucker\Ğ", 6);
        var repository = new SupportTicketListRepository(test.Configuration);
        async Task<List<int>> Search(string text) => (await repository.ListAsync(queue.ProductId, queue.Query(search: text))).Tickets.Select(ticket => ticket.id).ToList();
        Assert.Equal([percent], await Search("0%_[DONE]~"));
        Assert.Equal([plain], await Search(@"DRUCKER\"));
        Assert.Equal([plain], await Search($"SUP-{plain}"));
        Assert.Equal([percent, plain], await Search("SYNTHETIC"));
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Search("")))), ids => Assert.Equal([percent, plain], ids));
    }

    [Fact]
    public async Task Plain_lists_filter_by_department_status_and_priority()
    {
        var queue = await QueueAsync();
        var open = await TicketAsync(queue, "open", 5, "high");
        var closed = await TicketAsync(queue, "closed", 6, status: "closed");
        var repository = new SupportTicketListRepository(test.Configuration);
        Assert.Equal([queue.Department], await repository.GetUserDepartmentsAsync(queue.ProductId, queue.Agent));
        async Task<SupportTicketListResult> List(SupportTicketListMode mode, int userId, string priority = "all", string[]? statuses = null)
            => await repository.ListAsync(queue.ProductId, new()
            {
                Mode = mode,
                UserId = userId,
                DepartmentIds = [queue.Department],
                Priority = priority,
                Statuses = statuses ?? [],
                Page = 1,
                PageSize = 10,
                IncludeTotalCount = true
            });
        Assert.Equal([open, closed], (await List(SupportTicketListMode.Accessible, queue.Agent)).Tickets.Select(ticket => ticket.id));
        Assert.Equal(2, (await List(SupportTicketListMode.ToDepartments, queue.Agent)).TotalCount);
        Assert.Equal(0, (await List(SupportTicketListMode.FromDepartments, queue.Agent)).TotalCount);
        Assert.Equal(open, Assert.Single((await List(SupportTicketListMode.Accessible, queue.Agent, "high")).Tickets).id);
        Assert.Equal(closed, Assert.Single((await List(SupportTicketListMode.Accessible, queue.Agent, statuses: ["closed"])).Tickets).id);

        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.SupportTicketSlaPolicies (ProductId, Priority, FirstResponseMinutes, ResolutionMinutes, IsActive)
            VALUES (@ProductId, 'High', 5, 50, 1)
            """, new { queue.ProductId });
        Assert.Equal((5, 50), (await repository.GetSlaPoliciesAsync(queue.ProductId))["high"] is var policy ? (policy.FirstResponseMinutes, policy.ResolutionMinutes) : default);
        Assert.Single(await new SupportTicketDetailRepository(test.Configuration).GetSlaPoliciesAsync(queue.ProductId));
    }
}
