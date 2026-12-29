using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportTickets;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class SupportTicketTests(TestDatabase test)
{
    /// <summary>A requester of one department and an agent of the department the tickets go to.</summary>
    private sealed record Desk(TestProduct Product, int Requester, int Agent, int FromDepartment, int ToDepartment);

    private async Task<Desk> DeskAsync()
    {
        var product = await test.Data.ProductAsync();
        var requester = await test.Data.NewMemberAsync(product.Id);
        var agent = await test.Data.NewMemberAsync(product.Id);
        var from = await test.Data.DepartmentAsync(product.Id, "Sales");
        var to = await test.Data.DepartmentAsync(product.Id, "Support");
        await test.Data.DepartmentMemberAsync(from, requester);
        await test.Data.DepartmentMemberAsync(to, agent);
        return new(product, requester, agent, from, to);
    }

    private static CreateSupportTicketRequest Request(Desk desk, string? key = null, string title = "Printer") => new()
    {
        Title = title,
        Description = "It smokes",
        Priority = "high",
        ToDepartment = desk.ToDepartment,
        IdempotencyKey = key
    };

    private async Task<int> CreateAsync(Desk desk, string title = "Printer")
    {
        var repository = new SupportTicketCreateRepository(test.Configuration);
        return await repository.CreateAsync(desk.Product.Id, desk.Requester, Request(desk, title: title), desk.FromDepartment,
            await repository.GetActorContextAsync(desk.Product.Id, desk.Requester));
    }

    private Task<int> CountAsync(string table, int ticketId)
        => test.Data.ScalarAsync<int>($"SELECT COUNT(*) FROM dbo.{table} WHERE Ticket_ID = @ticketId", new { ticketId });

    [Fact]
    public async Task Ticket_is_created_with_its_departments_actor_and_history()
    {
        var desk = await DeskAsync();
        var repository = new SupportTicketCreateRepository(test.Configuration);
        var actor = await repository.GetActorContextAsync(desk.Product.Id, desk.Requester);
        Assert.Equal(("Ada Lovelace", desk.FromDepartment, "Sales"), (actor.ActorName, actor.DepartmentId, actor.DepartmentName));
        Assert.True(await repository.IsDepartmentInProductAsync(desk.Product.Id, desk.ToDepartment));
        Assert.False(await repository.IsDepartmentInProductAsync((await test.Data.ProductAsync()).Id, desk.ToDepartment));
        Assert.Equal("Support", (await repository.GetDepartmentNotificationTargetAsync(desk.Product.Id, desk.ToDepartment))!.DepartmentName);

        var ticketId = await CreateAsync(desk);
        var ticket = await new SupportTicketDetailRepository(test.Configuration).GetTicketAsync(desk.Product.Id, ticketId);
        Assert.Equal(("Printer", "open", "high", desk.FromDepartment, desk.ToDepartment, "Ada Lovelace"),
            (ticket!.title, ticket.status, ticket.priority, ticket.fromDepartment, ticket.toDepartment, ticket.createdBy.name));
        Assert.Null(ticket.assignedTo);
        Assert.True(await new SupportTicketDetailRepository(test.Configuration).CanAccessTicketAsync(desk.Product.Id, ticketId, desk.Agent));
        Assert.True(await new SupportTicketHistoryRepository(test.Configuration).CanAccessTicketAsync(desk.Product.Id, ticketId, desk.Requester));
        Assert.Equal("created", Assert.Single(await new SupportTicketHistoryRepository(test.Configuration).GetHistoryAsync(desk.Product.Id, ticketId)).actionType);
    }

    [Fact]
    public async Task Parallel_creates_with_the_same_key_make_one_ticket()
    {
        var desk = await DeskAsync();
        var key = Guid.NewGuid().ToString();
        var repository = new SupportTicketCreateRepository(test.Configuration);
        var writes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            () => repository.CreateWithReceiptAsync(desk.Product.Id, desk.Requester, Request(desk, key), desk.FromDepartment, new()))));

        Assert.Single(writes.Select(write => write.TicketId).Distinct());
        Assert.Single(writes, write => !write.Replayed);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Support_Tickets WHERE Product_ID = @Id", new { desk.Product.Id }));

        var changed = await repository.CreateWithReceiptAsync(desk.Product.Id, desk.Requester, Request(desk, key, "Another text"), desk.FromDepartment, new());
        Assert.True(changed.Conflict);
        var otherKey = await repository.CreateWithReceiptAsync(desk.Product.Id, desk.Requester, Request(desk, Guid.NewGuid().ToString()), desk.FromDepartment, new());
        Assert.NotEqual(writes[0].TicketId, otherKey.TicketId);
        Assert.Equal(72 * 60, await test.Data.ScalarAsync<int>(
            $"SELECT {test.Database.Dialect.DateDiff("minute", "CreatedAt", "ReplayUntil")} FROM dbo.SupportTicketCreateReceipts WHERE TicketId = @TicketId",
            new { otherKey.TicketId }));
    }

    [Fact]
    public async Task Replies_carry_author_and_department_and_stop_the_first_response_clock_only_for_agents()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var replies = new SupportTicketResponseRepository(test.Configuration);
        var details = new SupportTicketDetailRepository(test.Configuration);
        Assert.True(await replies.CanAccessTicketAsync(desk.Product.Id, ticketId, desk.Agent));
        Assert.True(await replies.ReplyReceiptSchemaAvailableAsync());

        await replies.AddResponseAsync(desk.Product.Id, ticketId, desk.Requester, "Please hurry", await replies.GetActorContextAsync(desk.Product.Id, desk.Requester));
        Assert.Null((await details.GetTicketAsync(desk.Product.Id, ticketId))!.FirstOperationalResponseAt);
        var answer = await replies.AddResponseAsync(desk.Product.Id, ticketId, desk.Agent, "On my way", await replies.GetActorContextAsync(desk.Product.Id, desk.Agent));
        Assert.NotNull((await details.GetTicketAsync(desk.Product.Id, ticketId))!.FirstOperationalResponseAt);
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_Responses (Ticket_ID, Content, Created_By, Is_Deleted)
            VALUES (@ticketId, '[[internal_note]] secret', @Agent, 0)
            """, new { ticketId, desk.Agent });

        var shown = await details.GetResponsesAsync(desk.Product.Id, ticketId);
        Assert.Equal([("Please hurry", "Ada Lovelace", "Sales"), ("On my way", "Ada Lovelace", "Support")],
            shown.Select(reply => (reply.content, reply.author.name, reply.author.department)));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => replies.DeleteResponseAsync(desk.Product.Id, ticketId, answer, desk.Requester, new()));
        Assert.Equal("On my way", await replies.DeleteResponseAsync(desk.Product.Id, ticketId, answer, desk.Agent, new()));
        Assert.Null(await replies.DeleteResponseAsync(desk.Product.Id, ticketId, answer, desk.Agent, new()));

        // Only the double brackets mark an internal note.
        var question = await replies.AddResponseAsync(
            desk.Product.Id,
            ticketId,
            desk.Agent,
            "What does [INTERNAL_NOTE] mean?",
            await replies.GetActorContextAsync(desk.Product.Id, desk.Agent));
        Assert.Contains(await details.GetResponsesAsync(desk.Product.Id, ticketId), reply => reply.content == "What does [INTERNAL_NOTE] mean?");
        Assert.NotNull(await replies.DeleteResponseAsync(desk.Product.Id, ticketId, question, desk.Agent, new()));
        Assert.Equal(["created", "response_added", "response_added", "response_deleted", "response_added", "response_deleted"],
            (await new SupportTicketHistoryRepository(test.Configuration).GetHistoryAsync(desk.Product.Id, ticketId)).Select(entry => entry.actionType));
    }

    [Fact]
    public async Task Author_without_a_recorded_department_gets_the_one_of_the_membership()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_Responses (Ticket_ID, Content, Created_By, Is_Deleted)
            VALUES (@ticketId, 'Old reply', @Agent, 0)
            """, new { ticketId, desk.Agent });
        var reply = Assert.Single(await new SupportTicketDetailRepository(test.Configuration).GetResponsesAsync(desk.Product.Id, ticketId));
        Assert.Equal("Support", reply.author.department);
    }

    [Fact]
    public async Task Parallel_replies_with_the_same_key_make_one_reply()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var replies = new SupportTicketResponseRepository(test.Configuration);
        var writes = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(
            () => replies.AddResponseWithReceiptAsync(desk.Product.Id, ticketId, desk.Agent, "Once", new(), "same-key"))));
        Assert.Single(writes.Select(write => write.ResponseId).Distinct());
        Assert.Single(writes, write => write.Status == TicketReplyWriteStatus.Created);
        Assert.Equal(5, writes.Count(write => write.Status == TicketReplyWriteStatus.Replayed));
        Assert.Equal(1, await CountAsync("Support_Ticket_Responses", ticketId));
        Assert.Equal(TicketReplyWriteStatus.Conflict, (await replies.AddResponseWithReceiptAsync(desk.Product.Id, ticketId, desk.Agent, "Twice", new(), "same-key")).Status);
        Assert.Equal(TicketReplyWriteStatus.NotFound, (await replies.AddResponseWithReceiptAsync(desk.Product.Id, int.MaxValue, desk.Agent, "Once", new(), "same-key")).Status);
    }

    [Theory]
    [InlineData("reply", "membership")]
    [InlineData("reply", "department")]
    [InlineData("reply", "user")]
    [InlineData("delete-ticket", "membership")]
    [InlineData("delete-ticket", "department")]
    [InlineData("convert", "membership")]
    [InlineData("convert", "department")]
    public async Task Access_that_ends_first_stops_the_waiting_change(string change, string revocation)
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        if (revocation == "membership")
            Assert.True(await ProductMembershipMutationLock.TryAcquireAsync(transaction, desk.Product.Id, default));
        await connection.ExecuteAsync(revocation switch
        {
            "membership" => "UPDATE dbo.Product_Users SET IS_DELETED = 1 WHERE Product_ID = @Id AND User_ID = @Agent",
            "department" => "UPDATE dbo.Department_Users SET Is_Deleted = 1 WHERE Department_ID = @ToDepartment AND User_ID = @Agent",
            _ => "UPDATE dbo.Users SET Is_Active = 0 WHERE ID = @Agent"
        }, new { desk.Product.Id, desk.Agent, desk.ToDepartment }, transaction);

        var pending = IsRefusedAsync(change, desk, ticketId);
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal(1, await CountAsync("Support_Ticket_History", ticketId));
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT CAST(Is_Deleted AS int) FROM dbo.Support_Tickets WHERE ID = @ticketId", new { ticketId }));
    }

    private async Task<bool> IsRefusedAsync(string change, Desk desk, int ticketId)
    {
        try
        {
            switch (change)
            {
                case "reply":
                    await new SupportTicketResponseRepository(test.Configuration).AddResponseAsync(desk.Product.Id, ticketId, desk.Agent, "Late", new());
                    return false;
                case "delete-ticket":
                    return !await new SupportTicketLifecycleRepository(test.Configuration).DeleteTicketAsync(desk.Product.Id, ticketId, desk.Agent, new());
                default:
                    await ConvertAsync(desk, ticketId, desk.Agent);
                    return false;
            }
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    [Theory]
    [InlineData("reply")]
    [InlineData("delete-ticket")]
    public async Task Department_place_stays_while_a_change_relies_on_it(string change)
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        // The change passes the access check and then waits for the ticket.
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Support_Tickets SET Updated_At = Updated_At WHERE ID = @ticketId", new { ticketId }, transaction);
        var pending = IsRefusedAsync(change, desk, ticketId);
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task Replies_wait_for_each_other_on_one_ticket_only()
    {
        var desk = await DeskAsync();
        var locked = await CreateAsync(desk);
        var free = await CreateAsync(desk);
        var replies = new SupportTicketResponseRepository(test.Configuration);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Support_Tickets SET Updated_At = Updated_At WHERE ID = @locked", new { locked }, transaction);

        var pending = replies.AddResponseAsync(desk.Product.Id, locked, desk.Agent, "Waits", new());
        await replies.AddResponseAsync(desk.Product.Id, free, desk.Agent, "Does not wait", new()).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(pending.IsCompleted);
        await transaction.CommitAsync();
        Assert.True(await pending > 0);
    }

    [Fact]
    public async Task Update_records_each_change_and_refuses_an_outdated_state()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var repository = new SupportTicketUpdateRepository(test.Configuration);
        Assert.True(await repository.CanAccessTicketAsync(desk.Product.Id, ticketId, desk.Agent));
        Assert.True(await repository.CanAssignTicketAsync(desk.Product.Id, desk.Product.OwnerUserId));
        Assert.True(await repository.IsUserInProductAsync(desk.Product.Id, desk.Agent));
        Assert.True(await repository.IsUserInDepartmentForProductAsync(desk.Product.Id, desk.Agent, desk.ToDepartment));
        Assert.False(await repository.IsUserInDepartmentForProductAsync(desk.Product.Id, desk.Requester, desk.ToDepartment));
        var state = (await repository.GetStateAsync(desk.Product.Id, ticketId))!;
        Assert.Equal(("open", "high", null, desk.ToDepartment), (state.OldStatus, state.OldPriority, state.OldAssigned, state.ToDepartmentId));

        var actor = await repository.GetActorContextAsync(desk.Product.Id, desk.Agent);
        var request = new UpdateSupportTicketRequest { Status = "Resolved", Priority = "low", AssignedTo = desk.Agent };
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            try
            {
                return (await repository.UpdateAsync(desk.Product.Id, ticketId, desk.Agent, request, state, actor))!.StatusChanged;
            }
            catch (SupportTicketConcurrencyException)
            {
                return false;
            }
        })));
        Assert.Single(outcomes, changed => changed);

        var ticket = (await new SupportTicketDetailRepository(test.Configuration).GetTicketAsync(desk.Product.Id, ticketId))!;
        Assert.Equal(("Resolved", "low", desk.Agent), (ticket.status, ticket.priority, ticket.assignedTo!.id));
        Assert.NotNull(ticket.completedAt);

        state = (await repository.GetStateAsync(desk.Product.Id, ticketId))!;
        await repository.UpdateAsync(desk.Product.Id, ticketId, desk.Agent, new() { Status = "open", Priority = "low", AssignedTo = null }, state, actor);
        var history = await new SupportTicketHistoryRepository(test.Configuration).GetHistoryAsync(desk.Product.Id, ticketId);
        Assert.Equal(
            ["created", "status_changed", "priority_changed", "assignment_changed", "status_changed", "reopened", "assignment_changed"],
            history.Select(entry => entry.actionType));
        Assert.Equal(("Unassigned", "Ada Lovelace"), (history.ElementAt(3).oldValue, history.ElementAt(3).newValue));
    }

    [Fact]
    public async Task Department_member_deletes_a_ticket_and_a_mere_author_cannot()
    {
        var desk = await DeskAsync();
        var author = await test.Data.NewMemberAsync(desk.Product.Id);
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, author, desk.ToDepartment);
        var repository = new SupportTicketLifecycleRepository(test.Configuration);
        Assert.False(await repository.CanAccessTicketAsync(desk.Product.Id, ticketId, author));
        Assert.True(await repository.CanAccessTicketAsync(desk.Product.Id, ticketId, desk.Agent));
        Assert.False(await repository.DeleteTicketAsync(desk.Product.Id, ticketId, author, new()));
        var actor = await repository.GetActorContextAsync(desk.Product.Id, desk.Agent);
        Assert.True(await repository.DeleteTicketAsync(desk.Product.Id, ticketId, desk.Agent, actor));
        Assert.False(await repository.DeleteTicketAsync(desk.Product.Id, ticketId, desk.Agent, actor));
        Assert.Equal(1, await CountAsync("Support_Ticket_History", ticketId));
    }

    private Task<TicketTaskConversionResult> ConvertAsync(Desk desk, int ticketId, int userId, int? sprintId = null, int? principalId = null)
        => new SupportTicketTaskConversionRepository(test.Configuration).ConvertAsync(desk.Product.Id, ticketId, userId, new()
        {
            Title = " Fix printer ",
            Description = "ığüşöç",
            ProductColumnId = desk.Product.TodoColumnId,
            Priority = "high",
            DueDate = "2026-06-01",
            SprintId = sprintId,
            AssigneePrincipalId = principalId
        }, new());

    [Fact]
    public async Task Ticket_becomes_a_task_with_assignee_sprint_and_link()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var repository = new SupportTicketTaskConversionRepository(test.Configuration);
        Assert.True(await repository.CanAccessTicketAsync(desk.Product.Id, ticketId, desk.Agent));
        Assert.Equal("Printer", (await repository.GetTicketAsync(desk.Product.Id, ticketId))!.Title);
        Assert.Equal(desk.Product.TodoColumnId, await repository.ResolveProductColumnAsync(desk.Product.Id, null));
        Assert.Equal(desk.Product.DoneColumnId, await repository.ResolveProductColumnAsync(desk.Product.Id, desk.Product.DoneColumnId));
        Assert.Equal("Ada Lovelace", await repository.GetDisplayNameAsync(desk.Agent));
        var sprintId = await test.Data.InsertAsync("""
            INSERT INTO dbo.TaskSprints (ProductId, Name, StartDate, EndDate, Status, IsDeleted) VALUES (@Id, 'Sprint', '2026-05-01', '2026-05-14', 'active', 0)
            """, new { desk.Product.Id });

        var principalId = await test.Data.ScalarAsync<int>("SELECT ID FROM dbo.Principals WHERE User_ID = @Requester", new { desk.Requester });
        var result = await ConvertAsync(desk, ticketId, desk.Agent, sprintId, principalId);
        Assert.Equal("Fix printer", result.Title);
        Assert.Equal((result.TaskId, "todo", "Ada Lovelace"), Assert.Single(result.LinkedTasks) is var task ? (task.Id, task.Status!, task.Assignee!) : default);
        Assert.Equal(result.TaskId, Assert.Single(await repository.GetLinkedTasksAsync(desk.Product.Id, ticketId)).Id);
        Assert.Equal(result.TaskId, Assert.Single(await new SupportTicketDetailRepository(test.Configuration).GetLinkedTasksAsync(desk.Product.Id, ticketId)).Id);
        Assert.Equal(desk.Requester, await test.Data.ScalarAsync<int>("SELECT AssigneeId FROM dbo.Tasks WHERE Id = @TaskId", new { result.TaskId }));
        Assert.Equal(sprintId, await test.Data.ScalarAsync<int>("SELECT SprintId FROM dbo.TaskSprintAssignments WHERE TaskId = @TaskId", new { result.TaskId }));

        await test.Data.ExecuteAsync("UPDATE dbo.TaskSprints SET Status = 'completed' WHERE Id = @sprintId", new { sprintId });
        await Assert.ThrowsAsync<ArgumentException>(() => ConvertAsync(desk, ticketId, desk.Agent, sprintId));
        var stranger = await test.Data.NewMemberAsync(desk.Product.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ConvertAsync(desk, ticketId, stranger));
    }

    [Theory]
    [InlineData("column")]
    [InlineData("sprint")]
    public async Task Conversion_waits_for_a_change_of_its_target(string target)
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var sprintId = await test.Data.InsertAsync("""
            INSERT INTO dbo.TaskSprints (ProductId, Name, StartDate, EndDate, Status, IsDeleted) VALUES (@Id, 'Sprint', '2026-05-01', '2026-05-14', 'active', 0)
            """, new { desk.Product.Id });
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(target == "column"
            ? "UPDATE dbo.ProductColumns SET IsDeleted = 1 WHERE Id = @id"
            : "UPDATE dbo.TaskSprints SET Status = 'completed' WHERE Id = @id", new { id = target == "column" ? desk.Product.TodoColumnId : sprintId }, transaction);
        var pending = ConvertAsync(desk, ticketId, desk.Agent, sprintId);
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => pending);
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Tasks WHERE ProductId = @Id", new { desk.Product.Id }));
    }

    [Fact]
    public async Task Following_twice_at_once_is_one_follower_and_lost_access_hides_it()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var repository = new SupportTicketInsightRepository(test.Configuration);
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            () => repository.SetFollowingAsync(desk.Product.Id, ticketId, desk.Agent, true)))), Assert.True);
        Assert.Equal((desk.Agent, "Ada Lovelace"), Assert.Single((await repository.GetFollowersAsync(desk.Product.Id, ticketId))!) is var one ? (one.UserId, one.Name) : default);

        var sent = new Dispatcher();
        var notifier = new SupportTicketFollowerNotifier(test.Configuration, sent);
        await notifier.NotifyAsync(desk.Product.Id, ticketId, desk.Requester, "t", "c");
        Assert.Equal([desk.Agent], Assert.Single(sent.Messages).UserIds);
        await notifier.NotifyAsync(desk.Product.Id, ticketId, desk.Agent, "t", "c");
        Assert.Single(sent.Messages);

        await test.Data.ExecuteAsync("UPDATE dbo.Department_Users SET Is_Deleted = 1 WHERE User_ID = @Agent", new { desk.Agent });
        Assert.Empty((await repository.GetFollowersAsync(desk.Product.Id, ticketId))!);
        Assert.True(await repository.SetFollowingAsync(desk.Product.Id, ticketId, desk.Agent, false));
        Assert.Equal(0, await CountAsync("Support_Ticket_Followers", ticketId));
    }

    private sealed class Dispatcher : INotificationDispatcher
    {
        public List<CreateNotificationMessage> Messages { get; } = [];

        public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Requester_is_told_about_a_reply_of_somebody_else()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var sent = new Dispatcher();
        var replies = new SupportTicketResponseRepository(test.Configuration, sent);
        await replies.AddResponseAsync(desk.Product.Id, ticketId, desk.Requester, "Hello?", new());
        Assert.Empty(sent.Messages);
        await replies.AddResponseAsync(desk.Product.Id, ticketId, desk.Agent, "Hello", new());
        Assert.Equal([desk.Requester], Assert.Single(sent.Messages).UserIds);
    }

    [Fact]
    public async Task Requester_history_counts_the_visible_tickets_only()
    {
        var desk = await DeskAsync();
        var hidden = await test.Data.DepartmentAsync(desk.Product.Id);
        var day = new DateTime(2026, 5, 4);
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Requester, desk.ToDepartment, createdAt: day);
        var older = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Requester, desk.ToDepartment, status: "resolved", createdAt: day.AddDays(-2));
        var newer = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Requester, desk.ToDepartment, createdAt: day.AddDays(-1));
        await test.Data.SupportTicketAsync(desk.Product.Id, desk.Requester, hidden, createdAt: day);

        var repository = new SupportTicketInsightRepository(test.Configuration);
        Assert.True(await repository.CanReadTicketAsync(desk.Product.Id, ticketId, desk.Agent));
        var history = (await repository.GetRequesterHistoryAsync(desk.Product.Id, ticketId, desk.Agent, 5))!;
        Assert.Equal((desk.Requester, 2, 1), (history.RequesterId, history.TotalCount, history.OpenCount));
        Assert.Equal([newer, older], history.Recent.Select(ticket => ticket.Id));
        Assert.Equal([newer], (await repository.GetRequesterHistoryAsync(desk.Product.Id, ticketId, desk.Agent, 1))!.Recent.Select(ticket => ticket.Id));
        Assert.Null(await repository.GetRequesterHistoryAsync(desk.Product.Id, ticketId, await test.Data.NewMemberAsync(desk.Product.Id), 5));
    }

    [Fact]
    public async Task Chat_finds_and_shares_accessible_tickets()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk, @"Folder C:\temp ~ ĞÜŞİ");
        await CreateAsync(desk, "Mouse");
        var chat = new SupportTicketChatRepository(test.Configuration);
        var departments = await chat.GetUserDepartmentsAsync(desk.Product.Id, desk.Agent);
        Assert.Equal([desk.ToDepartment], departments);
        Assert.Equal(2, (await chat.SearchAccessibleTicketsAsync(desk.Product.Id, desk.Agent, departments, null)).Count);
        foreach (var search in new[] { @"c:\TEMP", "~", "ĞÜŞ" })
        {
            var found = Assert.Single(await chat.SearchAccessibleTicketsAsync(desk.Product.Id, desk.Agent, departments, search));
            Assert.Equal((ticketId, "Ada Lovelace", "Unassigned", "Sales", "Support"), (found.Id, found.CreatedBy, found.AssignedTo, found.FromDepartment, found.ToDepartment));
        }
        Assert.Empty(await chat.SearchAccessibleTicketsAsync(desk.Product.Id, await test.Data.NewMemberAsync(desk.Product.Id), [], null));
        Assert.True(await chat.CanAccessTicketAsync(desk.Product.Id, ticketId, desk.Agent));

        var groupId = await test.Data.InsertAsync(
            "INSERT INTO dbo.ChatGroups (Name, ProductId, CreatedBy, IsActive) VALUES ('Desk', @Id, @Agent, 1)",
            new { desk.Product.Id, desk.Agent });
        Assert.False(await chat.CanAccessChatGroupAsync(desk.Product.Id, groupId, desk.Agent));
        await test.Data.ExecuteAsync("INSERT INTO dbo.ChatGroupMembers (GroupId, UserId) VALUES (@groupId, @Agent)", new { groupId, desk.Agent });
        Assert.True(await chat.CanAccessChatGroupAsync(desk.Product.Id, groupId, desk.Agent));
        var shared = (await chat.GetTicketAsync(desk.Product.Id, ticketId))!;
        // Whoever marks the conversation as read holds it; a message on its way gets its number afterwards.
        await using (var connection = await test.OpenAsync())
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await connection.ExecuteAsync("UPDATE dbo.ChatGroups SET Name = Name WHERE Id = @groupId", new { groupId }, transaction);
            var pending = chat.AddSupportTicketMessageAsync(groupId, desk.Agent, shared);
            Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
            await transaction.CommitAsync();
            await pending;
        }
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatMessages WHERE GroupId = @groupId", new { groupId }));
    }

    [Fact]
    public async Task Permissions_department_and_attachments_of_a_user_are_read()
    {
        var desk = await DeskAsync();
        var ticketId = await CreateAsync(desk);
        var permissions = (await new InteractiveTicketPermissionsService(test.Configuration).GetAsync(desk.Product.Id, ticketId, desk.Agent)).Value!;
        Assert.True(permissions is { CanRead: true, CanReply: true, CanDelete: true, CanAssign: false });
        Assert.False(
            (await new InteractiveTicketPermissionsService(test.Configuration).GetAsync(desk.Product.Id, ticketId, await test.Data.NewMemberAsync(desk.Product.Id))).Succeeded);

        // The oldest place wins; one without a date counts as older than all others.
        var undated = await test.Data.DepartmentAsync(desk.Product.Id, "Undated");
        await test.Data.ExecuteAsync("UPDATE dbo.Department_Users SET Joined_Date = '2020-01-01' WHERE User_ID = @Agent", new { desk.Agent });
        await test.Data.DepartmentMemberAsync(undated, desk.Agent);
        var departments = new SupportTicketUserDepartmentRepository(test.Configuration);
        Assert.Equal(
            (undated, "Undated", true),
            await departments.GetUserDepartmentAsync(desk.Product.Id, desk.Agent) is var found ? (found.DepartmentId!.Value, found.Department!, found.Found) : default);
        Assert.False((await departments.GetUserDepartmentAsync(desk.Product.Id, desk.Product.OwnerUserId)).Found);

        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_Attachments (Ticket_ID, File_Name, File_Size, File_Url)
            VALUES (@ticketId, 'a.pdf', '1 KB', '/a')
            """, new { ticketId });
        Assert.Equal("a.pdf", Assert.Single(await new SupportTicketDetailRepository(test.Configuration).GetAttachmentsAsync(ticketId)).name);
    }
}
