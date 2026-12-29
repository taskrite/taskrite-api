using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.DeliveryControl;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.DeliveryControl;
using TaskRite.Api.Infrastructure.SupportTickets;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class DeliveryControlTests(TestDatabase test)
{
    private readonly TaskServices _tasks = new(test.Configuration);

    [Fact]
    public async Task The_overview_opens_while_the_product_is_being_changed()
    {
        var product = await test.Data.ProductAsync();
        await using var connection = TaskRiteDatabase.From(test.Configuration).CreateConnection();
        await connection.OpenAsync();
        await using var change = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Products SET Description='changed' WHERE ID=@Id", new { product.Id }, change);

        var overview = Task.Run(() => GetAsync(product, new()));
        await Task.WhenAny(overview, Task.Delay(500));
        await change.CommitAsync();

        Assert.Equal(0, (await overview).Items.TotalCount);
    }

    [Fact]
    public async Task The_overview_rates_tasks_and_tickets()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var now = TurkeyTime.Now;
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name, Is_Deleted) VALUES (@Id, 'Destek', 0)", new { product.Id }, "ID");
        var overdue = await TaskAsync(product, member, now.AddDays(-2), "critical");
        var soon = await TaskAsync(product, member, now.AddDays(1), "low");
        var blockedColumn = await test.Data.ColumnAsync(product.Id, "blocked", 5);
        var blocked = await TaskAsync(product, null, null, "high", blockedColumn);
        await TaskAsync(product, member, now.AddDays(-9), "high", product.DoneColumnId);
        // Answered in time, answered never and overdue, and without an answer but still in time.
        var answered = await TicketAsync(product, department, member, "high", now.AddHours(-3));
        await AnswerAsync(answered, member, now.AddHours(-2));
        var late = await TicketAsync(product, department, null, "critical", now.AddDays(-2));
        var fresh = await TicketAsync(product, department, member, "low", now.AddMinutes(-30));

        var all = await GetAsync(product, new());

        Assert.Equal((3, 3), (all.Tasks.TotalCount, all.Tickets.TotalCount));
        Assert.Equal(6, all.Items.TotalCount);
        Assert.Equal("Critical", all.Health);
        Assert.Equal((1, 1, 1), (all.Summary.OverdueTasks, all.Summary.SlaBreached, all.Summary.DueSoonTasks));
        Assert.Equal(["Destek"], all.Departments);

        var task = all.Tasks.Items.Single(item => item.Id == overdue);
        Assert.Equal(("overdue", "Ada Lovelace", member), (task.PrimarySignal, task.Assignee, task.AssigneeUserId));
        Assert.InRange(task.RemainingMinutes!.Value, -2 * 24 * 60 - 1, -2 * 24 * 60);
        Assert.Contains("dueSoon", all.Tasks.Items.Single(item => item.Id == soon).Signals);
        Assert.Equal(("blocked", "Unassigned"), (all.Tasks.Items.Single(item => item.Id == blocked).PrimarySignal, all.Tasks.Items.Single(item => item.Id == blocked).Assignee));

        var inTime = all.Tickets.Items.Single(item => item.Id == answered);
        Assert.Equal((false, false, "active", "Destek"), (inTime.FirstResponseBreached, inTime.ResolutionBreached, inTime.SlaState, inTime.Department));
        Assert.Equal((12, "response"), (inTime.SlaPercentage, inTime.LastActivityType));
        Assert.InRange(inTime.SlaRemainingMinutes!.Value, 21 * 60 - 1, 21 * 60);
        var breached = all.Tickets.Items.Single(item => item.Id == late);
        Assert.Equal(("both", 100, "overdue"), (breached.SlaBreachType, breached.SlaPercentage, breached.PrimarySignal));
        Assert.Null(all.Tickets.Items.Single(item => item.Id == fresh).FirstResponseAt);
        Assert.Equal(new[] { late, overdue }.Order(), all.Attention.Take(2).Select(item => item.Id).Order());
    }

    [Fact]
    public async Task Filters_narrow_the_lists()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var now = TurkeyTime.Now;
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name, Is_Deleted) VALUES (@Id, 'Destek', 0)", new { product.Id }, "ID");
        var overdue = await TaskAsync(product, member, now.AddDays(-2), "critical");
        var soon = await TaskAsync(product, member, now.AddDays(1), "low");
        var ticket = await TicketAsync(product, department, member, "critical", now.AddDays(-2));

        async Task<IEnumerable<int>> IdsAsync(DeliveryControlRequest request) => (await GetAsync(product, request)).Items.Items.Select(item => item.Id);

        Assert.Equal([soon], await IdsAsync(new() { Priority = "low" }));
        Assert.Equal([overdue], await IdsAsync(new() { WorkType = "task", Signal = "overdue" }));
        Assert.Equal([ticket], await IdsAsync(new() { WorkType = "ticket", QuickView = "slaRisk" }));
        Assert.Equal([soon], await IdsAsync(new() { QuickView = "week" }));
        Assert.Equal([ticket], await IdsAsync(new() { DepartmentId = department }));
        Assert.Equal([ticket], await IdsAsync(new() { Search = "ticket" }));
        Assert.Equal(3, (await IdsAsync(new() { Search = "lovelace" })).Count());
        Assert.Equal([soon], await IdsAsync(new() { Risk = "medium" }));
        Assert.Empty(await IdsAsync(new() { Signal = "onTrack" }));
        var second = await GetAsync(product, new() { Page = 2, PageSize = 2 });
        Assert.Equal((1, 3, 2), (second.Items.Items.Count, second.Items.TotalCount, second.Items.TotalPages));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ServiceFor(member).GetAsync(product.Id, new()));
    }

    [Fact]
    public async Task An_update_is_requested_reminded_and_answered()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await TaskAsync(product, member, null, "high");
        var (manager, recipient) = (FollowupsOf(product.OwnerUserId), FollowupsOf(member));
        var request = new CreateDeliveryFollowup { WorkType = "Task", WorkId = taskId, OperationId = Guid.NewGuid() };

        var created = await manager.CreateAsync(product.Id, request, default);
        Assert.Equal((member, "awaitingResponse"), (created.RequestedToUserId, created.Status));
        Assert.InRange(created.RequestedAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(created.Id, (await manager.CreateAsync(product.Id, request, default)).Id);
        await RefusedAsync(409, () => manager.CreateAsync(product.Id, new() { WorkType = "Task", WorkId = taskId, OperationId = Guid.NewGuid() }, default));
        Assert.Equal(created.Id, Assert.Single(await recipient.ListAsync(product.Id, "Task", taskId, default)).Id);

        var remind = new DeliveryFollowupAction { OperationId = Guid.NewGuid() };
        await RefusedAsync(429, () => manager.ActAsync(product.Id, created.Id, "remind", remind, default));
        await test.Data.ExecuteAsync($"UPDATE dbo.DeliveryFollowups SET RequestedAt={test.Database.Dialect.DateAdd("hour", "-3", "RequestedAt")} WHERE Id=@Id", new { created.Id });
        Assert.NotNull((await manager.ActAsync(product.Id, created.Id, "remind", remind, default)).LastReminderAt);

        var overview = await GetAsync(product, new() { QuickView = "awaitingResponse" }, followUps: true);
        Assert.Equal(created.Id, Assert.Single(overview.Items.Items).OpenFollowupId);

        var answer = new DeliveryFollowupAction { OperationId = Guid.NewGuid(), Text = " Yarın biter " };
        var answered = await recipient.ActAsync(product.Id, created.Id, "answer", answer, default);
        Assert.Equal(("answered", "Yarın biter"), (answered.Status, answered.ResponseText));
        Assert.Equal("answered", (await recipient.ActAsync(product.Id, created.Id, "answer", answer, default)).Status);
        await RefusedAsync(409, () => manager.ActAsync(product.Id, created.Id, "cancel", new() { OperationId = Guid.NewGuid() }, default));
        Assert.Equal(1, await MessagesAsync(created.Id, "delivery-followup-request"));
        Assert.Equal(1, await MessagesAsync(created.Id, "delivery-followup-reminder"));
        // The answer carries the time of the database, which may be a little ahead of the clock the overview is asked for.
        async Task<string?> LastActivityAsync() => Assert.Single((await GetAsync(product, new(), followUps: true)).Tasks.Items).LastActivityType;
        for (var attempt = 0; attempt < 20 && await LastActivityAsync() != "followup_answer"; attempt++)
            await Task.Delay(100);
        Assert.Equal("followup_answer", await LastActivityAsync());
    }

    [Fact]
    public async Task Parallel_requests_create_one_followup_and_respect_the_hourly_limit()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var other = await test.Data.NewMemberAsync(product.Id, roleId: 1);
        var taskId = await TaskAsync(product, member, null, "high");

        // Two managers and two operations each: one open request for the recipient.
        var sameTask = await Task.WhenAll(new[]
        {
            product.OwnerUserId,
            other,
            product.OwnerUserId,
            other
        }.Select(user => Task.Run(() => TryCreateAsync(user, product, taskId, Guid.NewGuid()))));
        Assert.Equal([200, 409, 409, 409], sameTask.Order());

        // The same operation again and again is one request.
        var second = await TaskAsync(product, member, null, "high");
        var operation = Guid.NewGuid();
        Assert.All(
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => TryCreateAsync(product.OwnerUserId, product, second, operation)))),
            status => Assert.Equal(200, status));

        var requester = await test.Data.NewMemberAsync(product.Id, roleId: 1);
        for (var i = 0; i < 18; i++)
            await test.Data.ExecuteAsync("""
                INSERT INTO dbo.DeliveryFollowups(ProductId,WorkType,WorkId,RequestedByUserId,RequestedToUserId,OperationId,RequestedAt,Status)
                VALUES(@Id,'Task',@work,@requester,@member,NEWID(),SYSDATETIMEOFFSET(),'answered')
                """, new { product.Id, work = 1_000_000 + i, requester, member });
        var tasks = new List<int>();
        for (var i = 0; i < 6; i++)
            tasks.Add(await TaskAsync(product, member, null, "high"));
        var limited = await Task.WhenAll(tasks.Select(id => Task.Run(() => TryCreateAsync(requester, product, id, Guid.NewGuid()))));
        Assert.Equal([200, 200, 429, 429, 429, 429], limited.Order());
    }

    [Fact]
    public async Task Requests_end_when_the_work_or_the_requester_changes()
    {
        var product = await test.Data.ProductAsync();
        var (member, manager) = (await test.Data.NewMemberAsync(product.Id), await test.Data.NewMemberAsync(product.Id, roleId: 1));
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name, Is_Deleted) VALUES (@Id, 'Destek', 0)", new { product.Id }, "ID");
        await test.Data.ExecuteAsync("INSERT INTO dbo.Department_Users (Department_ID, User_ID, Is_Deleted) VALUES (@department, @manager, 0)", new { department, manager });
        var ticket = await TicketAsync(product, department, member, "high", TurkeyTime.Now);
        var taskId = await TaskAsync(product, member, null, "high");
        var onTicket = await FollowupsOf(manager).CreateAsync(product.Id, new() { WorkType = "Ticket", WorkId = ticket, OperationId = Guid.NewGuid() }, default);
        var onTask = await FollowupsOf(manager).CreateAsync(product.Id, new() { WorkType = "Task", WorkId = taskId, OperationId = Guid.NewGuid() }, default);

        await using (var connection = await test.OpenAsync())
        await using (var tx = await connection.BeginTransactionAsync())
        {
            var url = DeliveryFollowupAccess.ActionUrl(product.Id, "Task", taskId);
            Assert.True(await DeliveryFollowupAccess.MayNotifyAsync(connection, tx, product.Id, onTask.Id, member, url, default));
            Assert.False(await DeliveryFollowupAccess.MayNotifyAsync(connection, tx, product.Id, onTask.Id, manager, url, default));
        }

        await test.Data.ExecuteAsync("UPDATE dbo.Support_Tickets SET Assigned_To=@OwnerUserId WHERE ID=@ticket", new { product.OwnerUserId, ticket });
        await RefusedAsync(409, () => FollowupsOf(manager).ActAsync(product.Id, onTicket.Id, "cancel", new() { OperationId = Guid.NewGuid() }, default));
        Assert.Equal("work_or_recipient_changed", await ReasonAsync(onTicket.Id));

        await test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@manager", new { product.Id, manager });
        for (var after = await FollowupsOf(manager).ReconcileAsync(0, default); after != 0;)
            after = await FollowupsOf(manager).ReconcileAsync(after, default);
        Assert.Equal("requester_access_changed", await ReasonAsync(onTask.Id));
        Assert.Equal(
            1,
            await test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.DeliveryFollowupEvents WHERE FollowupId=@Id AND Kind='invalidated'", new { onTask.Id }));
    }

    [Fact]
    public async Task Parallel_actions_change_a_request_once()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var contested = await RequestAsync(product, member);
        var repeated = await RequestAsync(product, member);

        var different = await Concurrency.TogetherAsync(6, i => i % 2 == 0
            ? TryActAsync(member, product, contested.Id, "answer", new() { OperationId = Guid.NewGuid(), Text = "answer " + i })
            : TryActAsync(product.OwnerUserId, product, contested.Id, "cancel", new() { OperationId = Guid.NewGuid() }));
        var answer = new DeliveryFollowupAction { OperationId = Guid.NewGuid(), Text = "same" };
        var same = await Concurrency.TogetherAsync(4, _ => TryActAsync(member, product, repeated.Id, "answer", answer));

        Assert.Equal([200, 409, 409, 409, 409, 409], different.Order());
        Assert.All(same, status => Assert.Equal(200, status));
        Assert.Equal(1, await EventsAsync(contested.Id, "answered") + await EventsAsync(contested.Id, "cancelled"));
        Assert.Equal(1, await EventsAsync(repeated.Id, "answered"));
    }

    [Fact]
    public async Task An_action_waits_for_a_new_assignee_and_is_then_refused()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var request = await RequestAsync(product, member);

        var status = await test.WaitsForAsync(
            (connection, tx) => connection.ExecuteAsync("""
                UPDATE dbo.Tasks SET AssigneeId=@OwnerUserId,AssigneePrincipalId=(SELECT ID FROM dbo.Principals WHERE User_ID=@OwnerUserId) WHERE Id=@WorkId
                """, new { product.OwnerUserId, request.WorkId }, tx),
            () => TryActAsync(product.OwnerUserId, product, request.Id, "cancel", new() { OperationId = Guid.NewGuid() }));

        Assert.Equal(409, status);
        Assert.Equal("work_or_recipient_changed", await ReasonAsync(request.Id));
    }

    [Fact]
    public async Task Reconciliation_waits_for_a_withdrawn_membership_and_cancels_once()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var manager = await test.Data.NewMemberAsync(product.Id, roleId: 1);
        var request = await RequestAsync(product, member, manager);

        await test.WaitsForAsync(
            (connection, tx) => connection.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@manager", new { product.Id, manager }, tx),
            () => Concurrency.TogetherAsync(3, _ => FollowupsOf(manager).ReconcileAsync(request.Id - 1, default)));

        Assert.Equal("requester_access_changed", await ReasonAsync(request.Id));
        Assert.Equal(1, await EventsAsync(request.Id, "invalidated"));
    }

    private async Task<DeliveryFollowup> RequestAsync(TestProduct product, int recipient, int? requester = null)
        => await FollowupsOf(requester ?? product.OwnerUserId).CreateAsync(product.Id,
            new() { WorkType = "Task", WorkId = await TaskAsync(product, recipient, null, "high"), OperationId = Guid.NewGuid() }, default);

    private async Task<int> TryActAsync(int userId, TestProduct product, int id, string action, DeliveryFollowupAction request)
    {
        try
        {
            await FollowupsOf(userId).ActAsync(product.Id, id, action, request, default);
            return 200;
        }
        catch (DeliveryFollowupException error)
        {
            return error.StatusCode;
        }
    }

    private Task<int> EventsAsync(int id, string kind)
        => test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.DeliveryFollowupEvents WHERE FollowupId=@id AND Kind=@kind", new { id, kind });

    private Task<int> MessagesAsync(int id, string kind)
        => test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.NotificationOutboxV1 WHERE AggregateId=@id AND EventType=@kind", new { id, kind });

    private Task<string?> ReasonAsync(int id) => test.Data.ScalarAsync<string>("SELECT CancellationReason FROM dbo.DeliveryFollowups WHERE Id=@id", new { id });

    private async Task<int> TryCreateAsync(int userId, TestProduct product, int taskId, Guid operation)
    {
        try
        {
            await FollowupsOf(userId).CreateAsync(product.Id, new() { WorkType = "Task", WorkId = taskId, OperationId = operation }, default);
            return 200;
        }
        catch (DeliveryFollowupException error)
        {
            return error.StatusCode;
        }
    }

    private static async Task RefusedAsync(int status, Func<Task> action)
        => Assert.Equal(status, (await Assert.ThrowsAsync<DeliveryFollowupException>(action)).StatusCode);

    private IConfiguration WithFollowups => test.ConfigurationWith(("DeliveryControl:FollowUps:Enabled", "true"), ("Notifications:TransactionalOutbox:Enabled", "true"));

    private DeliveryFollowupService FollowupsOf(int userId) => new(WithFollowups, new Actor(userId));

    private DeliveryControlService ServiceFor(int userId, bool followUps = false)
    {
        var configuration = followUps ? WithFollowups : test.Configuration;
        return new(configuration, new Actor(userId), new ProductAccessService(configuration), new SupportTicketListRepository(configuration));
    }

    private Task<DeliveryControlResponse> GetAsync(TestProduct product, DeliveryControlRequest request, bool followUps = false)
        => ServiceFor(product.OwnerUserId, followUps).GetAsync(product.Id, request);

    private Task<int> TaskAsync(TestProduct product, int? assignee, DateTime? due, string priority, int? column = null)
        => _tasks.CreateTaskAsync(product, TestData.Unique("task"), request =>
        {
            request.AssigneeId = assignee;
            request.DueDate = due?.ToString("yyyy-MM-ddTHH:mm:ss");
            request.Priority = priority;
            request.ProductColumnId = column ?? product.TodoColumnId;
        });

    private Task<int> TicketAsync(TestProduct product, int department, int? assignee, string priority, DateTime createdAt)
        => test.Data.InsertAsync("""
            INSERT INTO dbo.Support_Tickets (Product_ID, Title, Description, Status, Priority, From_Department, To_Department, Created_By, Assigned_To, Created_At, Is_Deleted)
            VALUES (@Id, @title, '', 'open', @priority, @department, @department, @OwnerUserId, @assignee, @createdAt, 0)
            """, new { product.Id, title = TestData.Unique("ticket"), priority, department, product.OwnerUserId, assignee, createdAt }, "ID");

    private async Task AnswerAsync(int ticketId, int userId, DateTime at)
    {
        var response = await test.Data.InsertAsync(
            """
            INSERT INTO dbo.Support_Ticket_Responses (Ticket_ID, Content, Created_By, Created_At, Is_Deleted)
            VALUES (@ticketId, 'Bakıyoruz', @userId, @at, 0)
            """, new { ticketId, userId, at }, "ID");
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_History (Ticket_ID, Action_Type, Field_Changed, New_Value, Actor_User_ID, Created_At)
            VALUES (@ticketId, 'response_added', 'public_agent_response', @response, @userId, @at)
            """, new { ticketId, response = response.ToString(), userId, at = at.AddMinutes(-1) });
    }

    private sealed record Actor(int UserId) : ICurrentUserService
    {
        public bool IsAuthenticated => true;
    }
}
