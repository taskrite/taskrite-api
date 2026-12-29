using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportOperations;
using TaskRite.Api.Application.SupportOperations.Models;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.SupportOperations;
using TaskRite.Api.Infrastructure.SupportTickets;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class SupportOperationsTests(TestDatabase test)
{
    private readonly SupportOperationsStore _store = new(new SupportOperationsDatabase(test.Configuration));
    private readonly SupportReplyPresenceStore _presence = new(new SupportOperationsDatabase(test.Configuration));

    private sealed record Desk(TestProduct Product, int Agent, int Department);

    /// <summary>Unlike other areas, support operations also ask for an account membership.</summary>
    private async Task<Desk> DeskAsync()
    {
        var product = await test.Data.ProductAsync();
        var department = await test.Data.DepartmentAsync(product.Id);
        return new(product, await AgentAsync(product, department), department);
    }

    private async Task<int> AgentAsync(TestProduct product, int department)
    {
        var agent = await test.Data.NewMemberAsync(product.Id);
        await test.Data.ExecuteAsync("INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@AccountId, @agent, 'member')", new { product.AccountId, agent });
        await test.Data.DepartmentMemberAsync(department, agent);
        return agent;
    }

    private static SupportEscalationPolicy Policy(long version, bool enabled = true, int? escalation = 30, int? warning = 15, bool notifyAssignee = false, params int[] recipients)
        => new(enabled, warning, escalation, notifyAssignee, recipients, true, version);

    [Fact]
    public async Task Preferences_are_replaced_as_a_whole_also_by_parallel_requests()
    {
        var userId = await test.Data.UserAsync();
        Assert.All(await _store.GetPreferencesAsync(userId, default), preference => Assert.True(preference.Enabled));
        SupportNotificationPreference[] All(bool enabled) => SupportOperationsPolicy.Events.Select(name => new SupportNotificationPreference(name, enabled)).ToArray();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => _store.SetPreferencesAsync(userId, All(i % 2 == 0), default))));
        var saved = await _store.GetPreferencesAsync(userId, default);
        Assert.Equal(SupportOperationsPolicy.Events.Length, saved.Length);
        Assert.Single(saved.Select(preference => preference.Enabled).Distinct());
        await Assert.ThrowsAsync<SupportOperationException>(() => _store.SetPreferencesAsync(userId, [], default));
    }

    [Fact]
    public async Task Policy_has_one_winner_per_version()
    {
        var desk = await DeskAsync();
        var manager = desk.Product.OwnerUserId;
        Assert.Equal(0, (await _store.GetPolicyAsync(desk.Product.Id, manager, default)).Version);
        for (var version = 0; version < 2; version++)
        {
            var outcomes = await Task.WhenAll(Enumerable.Range(1, 5).Select(i => Task.Run(async () =>
            {
                try
                {
                    return await _store.SetPolicyAsync(desk.Product.Id, manager, Policy(version, escalation: i, recipients: desk.Agent), default);
                }
                catch (SupportOperationException error) when (error.Status == 409)
                {
                    return -1;
                }
            })));
            Assert.Equal(version + 1, Assert.Single(outcomes, outcome => outcome > 0));
        }
        var saved = await _store.GetPolicyAsync(desk.Product.Id, manager, default);
        Assert.Equal((true, 15, false, true, 2L), (saved.Enabled, saved.WarningMinutes, saved.NotifyAssignee, saved.MandatorySla, saved.Version));
        Assert.Equal(desk.Agent, Assert.Single(saved.RecipientUserIds));

        var stranger = await test.Data.UserAsync();
        Assert.Equal(
            400,
            (await Assert.ThrowsAsync<SupportOperationException>(() => _store.SetPolicyAsync(desk.Product.Id, manager, Policy(2, recipients: stranger), default))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<SupportOperationException>(() => _store.GetPolicyAsync(desk.Product.Id, desk.Agent, default))).Status);
    }

    [Fact]
    public async Task Policy_change_waits_for_the_end_of_the_managers_membership()
    {
        var desk = await DeskAsync();
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Users SET Is_Active = 0 WHERE ID = @OwnerUserId", new { desk.Product.OwnerUserId }, transaction);
        var pending = _store.SetPolicyAsync(desk.Product.Id, desk.Product.OwnerUserId, Policy(0), default);
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<SupportOperationException>(() => pending)).Status);
    }

    [Fact]
    public async Task Ticket_is_readable_for_its_people_and_stays_so_during_a_transaction()
    {
        var desk = await DeskAsync();
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department);
        var stranger = await AgentAsync(desk.Product, await test.Data.DepartmentAsync(desk.Product.Id));
        await using var connection = await test.OpenAsync();
        Assert.True(await SupportOperationsAuthorization.CanRead(connection, null, desk.Product.Id, ticketId, desk.Agent, default));
        Assert.False(await SupportOperationsAuthorization.CanRead(connection, null, desk.Product.Id, ticketId, stranger, default));

        await using var transaction = await connection.BeginLockingTransactionAsync();
        Assert.True(await SupportOperationsAuthorization.CanRead(connection, transaction, desk.Product.Id, ticketId, desk.Agent, default));
        var revocation = test.Data.ExecuteAsync("UPDATE dbo.Department_Users SET Is_Deleted = 1 WHERE User_ID = @Agent", new { desk.Agent });
        var move = test.Data.ExecuteAsync("UPDATE dbo.Support_Tickets SET To_Department = NULL WHERE ID = @ticketId", new { ticketId });
        await Task.Delay(300);
        Assert.False(revocation.IsCompleted || move.IsCompleted);
        await transaction.CommitAsync();
        await Task.WhenAll(revocation, move);
        Assert.False(await SupportOperationsAuthorization.CanRead(connection, null, desk.Product.Id, ticketId, desk.Agent, default));
    }

    [Fact]
    public async Task Presence_tells_the_others_and_survives_parallel_updates()
    {
        var desk = await DeskAsync();
        var second = await AgentAsync(desk.Product, desk.Department);
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department);
        var other = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department);
        var mine = Guid.NewGuid().ToString("N");
        var theirs = Guid.NewGuid().ToString("N");
        Task<int> Rows() => test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SupportReplyPresence WHERE ConnectionId = @mine", new { mine });

        Assert.False(await _presence.UpdateAsync(desk.Product.Id, ticketId, second, theirs, null, default));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => _presence.UpdateAsync(
            desk.Product.Id,
            i % 2 == 0 ? ticketId : other,
            desk.Agent,
            mine,
            true,
            default))));
        Assert.Equal(1, await Rows());
        Assert.False(await _presence.UpdateAsync(desk.Product.Id, ticketId, desk.Agent, mine, true, default));
        Assert.Equal(1, await Rows());
        Assert.True(await _presence.UpdateAsync(desk.Product.Id, ticketId, second, theirs, null, default));
        var seconds = await test.Data.ScalarAsync<int>(
            $"SELECT {test.Database.Dialect.DateDiff("second", "SYSUTCDATETIME()", "ExpiresAt")} FROM dbo.SupportReplyPresence WHERE ConnectionId = @mine",
            new { mine });
        Assert.InRange(seconds, 40, 46);

        await _presence.UpdateAsync(desk.Product.Id, ticketId, desk.Agent, mine, false, default);
        Assert.False(await _presence.UpdateAsync(desk.Product.Id, ticketId, second, theirs, null, default));
        await _presence.UpdateAsync(desk.Product.Id, ticketId, desk.Agent, mine, true, default);
        await _presence.ClearAsync(desk.Agent, mine, default);
        Assert.Equal(0, await Rows());
        Assert.Null(await _presence.UpdateAsync(desk.Product.Id, ticketId, await test.Data.UserAsync(), theirs, true, default));
    }

    private SupportEscalations Escalations() => new(new SupportOperationsDatabase(test.Configuration), new SilentHub());

    /// <summary>Runs cycles until every due row was looked at, whatever other tests left behind.</summary>
    private async Task RunCyclesAsync(int parallel = 1)
    {
        for (var i = 0; i < 40; i++)
        {
            await Task.WhenAll(Enumerable.Range(0, parallel).Select(_ => Task.Run(() => Escalations().Cycle(default))));
            if (await test.Data.ScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.SupportEscalationSchedule
                WHERE AvailableAt <= SYSUTCDATETIME() AND LeaseUntil IS NULL
                """) == 0)
                return;
        }
        Assert.Fail("The schedule was not worked off.");
    }

    private Task MakeDueAsync(int ticketId)
        => test.Data.ExecuteAsync("UPDATE dbo.SupportEscalationSchedule SET AvailableAt = '2020-01-01' WHERE TicketId = @ticketId", new { ticketId });

    private Task<List<SupportSlaEvent>> EventsAsync(Desk desk, int ticketId) => _store.GetSlaEventsAsync(desk.Product.Id, ticketId, desk.Agent, default);

    [Fact]
    public async Task Parallel_workers_raise_each_event_once_with_the_computed_deadline()
    {
        var desk = await DeskAsync();
        await _store.SetPolicyAsync(desk.Product.Id, desk.Product.OwnerUserId, Policy(0), default);
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.SupportTicketSlaPolicies (ProductId, Priority, FirstResponseMinutes, ResolutionMinutes, IsActive)
            VALUES (@Id, 'high', 60, 125, 1)
            """, new { desk.Product.Id });
        var now = TurkeyTime.Now;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        // Created two hours ago: the first response is 60 minutes late (breach and escalation after 30),
        // the resolution is due in 5 minutes (warning 15 minutes ahead).
        var createdAt = now.AddHours(-2);
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department, priority: "high", createdAt: createdAt);
        var closed = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department, status: "closed", priority: "high", createdAt: createdAt);

        await RunCyclesAsync(parallel: 4);
        await MakeDueAsync(ticketId);
        await RunCyclesAsync(parallel: 4);

        var events = await EventsAsync(desk, ticketId);
        Assert.Equal([("FirstResponse", "SLABreached"), ("FirstResponse", "SLAEscalated"), ("Resolution", "SLAWarning")],
            events.Select(raised => (raised.Target, raised.EventType)).Order());
        Assert.All(events, raised => Assert.Equal(TurkeyTime.ToOffset(createdAt.AddMinutes(raised.Target == "FirstResponse" ? 60 : 125)).UtcDateTime, raised.Deadline.UtcDateTime));
        Assert.Empty(await EventsAsync(desk, closed));
        Assert.Equal(3, await test.Data.ScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.Support_Ticket_History
            WHERE Ticket_ID = @ticketId AND Action_Type = 'sla_escalation'
            """, new { ticketId }));
        // Like every other history entry, in Turkey local time.
        var recordedAt = await test.Data.ScalarAsync<DateTime>("SELECT MAX(Created_At) FROM dbo.Support_Ticket_History WHERE Ticket_ID = @ticketId", new { ticketId });
        Assert.InRange(recordedAt, now.AddMinutes(-1), now.AddMinutes(5));
        Assert.Equal(2, await test.Data.ScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.SupportEscalationSchedule
            WHERE TicketId = @ticketId AND LeaseToken IS NULL AND Attempts = 0
            """, new { ticketId }));
        Assert.Equal(
            403,
            (await Assert.ThrowsAsync<SupportOperationException>(async () => await _store.GetSlaEventsAsync(
                desk.Product.Id,
                ticketId,
                await test.Data.UserAsync(),
                default))).Status);
    }

    [Fact]
    public async Task Evaluation_waits_for_a_reply_and_sees_it()
    {
        var desk = await DeskAsync();
        await _store.SetPolicyAsync(desk.Product.Id, desk.Product.OwnerUserId, Policy(0, enabled: false), default);
        await RunCyclesAsync();
        var now = TurkeyTime.Now;
        // High priority: the first response was due 120 minutes after creation, 10 minutes ago. The reply came in time.
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department, priority: "high", createdAt: now.AddMinutes(-130));
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.SupportEscalationSchedule (TicketId, Target, Deadline, AvailableAt)
            VALUES (@ticketId, 'FirstResponse', @deadline, '2020-01-01')
            """,
            new { ticketId, deadline = TurkeyTime.ToOffset(now.AddMinutes(-10)).ToUniversalTime() });
        await test.Data.ExecuteAsync("UPDATE dbo.SupportEscalationPolicies SET Enabled = 1 WHERE ProductId = @Id", new { desk.Product.Id });

        // Another instance is admitting tickets, so this cycle only evaluates.
        await using var admitting = await test.OpenAsync();
        await using var admission = await admitting.BeginTransactionAsync();
        Assert.True(await admission.LockAsync("TaskRite:SupportEscalationSchedule", TimeSpan.FromSeconds(5)));

        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Support_Tickets SET Updated_At = Updated_At WHERE ID = @ticketId", new { ticketId }, transaction);
        var pending = Escalations().Cycle(default);
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(400)));
        var responseId = await connection.ExecuteScalarAsync<int>(
            "INSERT INTO dbo.Support_Ticket_Responses (Ticket_ID, Content, Created_By, Created_At, Is_Deleted) VALUES (@ticketId, 'In time', @Agent, @at, 0)"
                + test.Database.Dialect.ReturnIdentity("ID"),
            new { ticketId, desk.Agent, at = now.AddMinutes(-60) }, transaction);
        await connection.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_History (Ticket_ID, Action_Type, Field_Changed, New_Value, Actor_User_ID)
            VALUES (@ticketId, 'response_added', 'public_agent_response', @value, @Agent)
            """, new { ticketId, value = responseId.ToString(), desk.Agent }, transaction);
        await transaction.CommitAsync();
        await pending.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Empty(await EventsAsync(desk, ticketId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cycle_and_a_reply_to_another_ticket_do_not_block_each_other_forever(bool scheduled)
    {
        var desk = await DeskAsync();
        await _store.SetPolicyAsync(desk.Product.Id, desk.Product.OwnerUserId, Policy(0), default);
        await RunCyclesAsync();
        var due = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department, createdAt: TurkeyTime.Now);
        var answered = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department, createdAt: TurkeyTime.Now);
        if (scheduled)
        {
            await RunCyclesAsync();
            await MakeDueAsync(due);
        }

        // The steps of a reply, with the cycle in between.
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginLockingTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Support_Tickets SET Updated_At = Updated_At WHERE ID = @answered", new { answered }, transaction);
        await connection.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_Responses (Ticket_ID, Content, Created_By, Created_At, Is_Deleted)
            VALUES (@answered, 'Answer', @Agent, @now, 0)
            """,
            new { answered, desk.Agent, now = TurkeyTime.Now }, transaction);
        var cycle = Task.Run(() => Escalations().Cycle(default));
        await Task.WhenAny(cycle, Task.Delay(500));
        await connection.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_History (Ticket_ID, Action_Type, Actor_User_ID)
            VALUES (@answered, 'response_added', @Agent)
            """,
            new { answered, desk.Agent }, transaction);
        await transaction.CommitAsync();
        await cycle.WaitAsync(TimeSpan.FromSeconds(20));
        await RunCyclesAsync();
        Assert.Equal(4, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SupportEscalationSchedule WHERE TicketId IN (@due, @answered)", new { due, answered }));
    }

    [Fact]
    public async Task Failed_evaluation_is_released_with_a_growing_delay_and_expired_presence_is_removed()
    {
        var desk = await DeskAsync();
        await _store.SetPolicyAsync(desk.Product.Id, desk.Product.OwnerUserId, Policy(0), default);
        const int absentTicket = int.MaxValue;
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.SupportReplyPresence (TicketId, UserId, ConnectionId, ExpiresAt)
            VALUES (@absentTicket, @Agent, @connection, '2020-01-01')
            """,
            new { absentTicket, desk.Agent, connection = Guid.NewGuid().ToString("N") });
        await RunCyclesAsync();
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.SupportReplyPresence WHERE TicketId = @absentTicket", new { absentTicket }));

        // Unreadable recipients break the evaluation of this ticket.
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department);
        await test.Data.ExecuteAsync("UPDATE dbo.SupportEscalationPolicies SET RecipientUserIds = '{}' WHERE ProductId = @Id", new { desk.Product.Id });
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => Escalations().Cycle(default));
        var delay = await test.Data.ScalarAsync<int>($"""
            SELECT MAX({test.Database.Dialect.DateDiff("second", "SYSUTCDATETIME()", "AvailableAt")}) FROM dbo.SupportEscalationSchedule
            WHERE TicketId = @ticketId AND LastCode = 'cycle_retry' AND LeaseToken IS NULL
            """, new { ticketId });
        Assert.InRange(delay, 25, 31);
        await test.Data.ExecuteAsync("""
            DELETE FROM dbo.SupportEscalationSchedule
            WHERE TicketId = @ticketId;
            UPDATE dbo.SupportEscalationPolicies
            SET Enabled = 0, RecipientUserIds = '[]'
            WHERE ProductId = @Id
            """,
            new { ticketId, desk.Product.Id });
    }

    [Fact]
    public async Task Enabled_operations_write_one_message_per_reader_who_wants_it()
    {
        var desk = await DeskAsync();
        var muted = await AgentAsync(desk.Product, desk.Department);
        await _store.SetPreferencesAsync(muted, SupportOperationsPolicy.Events.Select(name => new SupportNotificationPreference(name, name != "TicketCreated")).ToArray(), default);
        var configuration = test.ConfigurationWith(("SupportOperations:Enabled", "true"));
        Task<int> Messages(int ticketId) => test.Data.ScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.NotificationOutboxV1
            WHERE AggregateId = @ticketId AND ProductId = @Id
            """, new { ticketId, desk.Product.Id });

        var ticketId = await new SupportTicketCreateRepository(configuration).CreateAsync(desk.Product.Id, desk.Product.OwnerUserId,
            new() { Title = "New", ToDepartment = desk.Department }, desk.Department, new());
        Assert.Equal(1, await Messages(ticketId));

        var updates = new SupportTicketUpdateRepository(configuration);
        var state = (await updates.GetStateAsync(desk.Product.Id, ticketId))!;
        await updates.UpdateAsync(desk.Product.Id, ticketId, desk.Product.OwnerUserId, new() { AssignedTo = desk.Agent }, state, new());
        Assert.Equal(3, await Messages(ticketId));

        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginLockingTransactionAsync();
        Task<bool> CanDeliver(int user, string kind)
            => SupportOperationNotifications.CanDeliver(connection, transaction, desk.Product.Id, ticketId, user, kind, desk.Product.OwnerUserId, default);
        Assert.True(await CanDeliver(desk.Agent, "TicketCreated"));
        Assert.False(await CanDeliver(muted, "TicketCreated"));
        Assert.False(await CanDeliver(desk.Product.OwnerUserId, "TicketCreated"));
    }

    [Fact]
    public async Task Escalation_writes_one_message_for_assignee_and_recipient()
    {
        var desk = await DeskAsync();
        var recipient = await AgentAsync(desk.Product, desk.Department);
        await _store.SetPolicyAsync(
            desk.Product.Id,
            desk.Product.OwnerUserId,
            Policy(0, escalation: null, warning: null, notifyAssignee: true, recipients: [recipient, desk.Agent]),
            default);
        // Critical: the first response was due after an hour, the resolution is due after eight.
        var ticketId = await test.Data.SupportTicketAsync(
            desk.Product.Id,
            desk.Product.OwnerUserId,
            desk.Department,
            desk.Agent,
            priority: "critical",
            createdAt: TurkeyTime.Now.AddHours(-2));
        await RunCyclesAsync(parallel: 3);
        await MakeDueAsync(ticketId);
        await RunCyclesAsync(parallel: 3);
        Assert.Equal("SLABreached", Assert.Single(await EventsAsync(desk, ticketId)).EventType);
        Assert.Equal(
            2,
            await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.NotificationOutboxV1 WHERE AggregateId = @ticketId AND ProductId = @Id", new { ticketId, desk.Product.Id }));
    }

    [Fact]
    public async Task Reply_writes_the_requesters_message_in_the_same_transaction()
    {
        var desk = await DeskAsync();
        var ticketId = await test.Data.SupportTicketAsync(desk.Product.Id, desk.Product.OwnerUserId, desk.Department);
        var replies = new SupportTicketResponseRepository(test.ConfigurationWith((TaskRite.Api.Application.Messaging.NotificationOutboxContract.ProducerFlag, "true")));
        await replies.AddResponseAsync(desk.Product.Id, ticketId, desk.Agent, "Answer", new());
        await replies.AddResponseAsync(desk.Product.Id, ticketId, desk.Product.OwnerUserId, "Thanks", new());
        Assert.Equal(1, await test.Data.ScalarAsync<int>(
            """
            SELECT COUNT(*)
            FROM dbo.NotificationOutboxV1
            WHERE AggregateId = @ticketId AND EventType = 'support-ticket-reply'
            """, new { ticketId }));
    }

    /// <summary>A hub nobody listens to.</summary>
    private sealed class SilentHub : IRealtimeNotifier, IHubClients, IClientProxy
    {
        public IHubClients Clients => this;
        public IClientProxy All => this;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Client(string connectionId) => this;
        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => this;
        public IClientProxy Group(string groupName) => this;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => this;
        public IClientProxy User(string userId) => this;
        public IClientProxy Users(IReadOnlyList<string> userIds) => this;
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
