using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.Messages;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class NotificationTests(TestDatabase test)
{
    private const string Mine = " FROM dbo.NotificationOutboxV1 WHERE ProductId=@Id";

    private readonly RecordingRealtime _realtime = new();

    private readonly IConfiguration _outbox = test.ConfigurationWith(
        ("Notifications:TransactionalOutbox:Enabled", "true"), ("Notifications:OutboxDispatcher:Enabled", "true"),
        ("Tasks:GlobalConcurrency:Enabled", "true"), ("Chat:DurableMessages:Enabled", "true"));

    private NotificationOutboxStore Store => new(_outbox);

    [Fact]
    public async Task Appending_the_same_event_again_keeps_one_row_and_other_content_is_refused()
    {
        var product = await test.Data.ProductAsync();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AppendAsync(product, 1)));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*)" + Mine, product));
        await Assert.ThrowsAsync<NotificationOutboxUnavailableException>(() => AppendAsync(product, 1, "başka"));
        await Assert.ThrowsAsync<NotificationOutboxUnavailableException>(() => AppendAsync(product with { AccountId = product.AccountId + 1000000 }, 2));
    }

    [Fact]
    public async Task Parallel_dispatchers_never_claim_the_same_event()
    {
        await DrainAsync();
        var product = await test.Data.ProductAsync();
        for (var i = 1; i <= 40; i++)
            await AppendAsync(product, i);

        var leases = (await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            var mine = new List<NotificationOutboxLease>();
            while (await Store.ClaimAsync(3, default) is { Count: > 0 } batch)
                mine.AddRange(batch);
            return mine;
        }))).SelectMany(batch => batch).ToList();
        Assert.Equal(Enumerable.Range(1, 40), leases.Select(lease => lease.AggregateId).Order());
        Assert.Equal(40, leases.Select(lease => lease.LeaseToken).Distinct().Count());
        Assert.All(leases, lease => Assert.Equal((1, 1L, product.Id), (lease.AttemptCount, lease.LeaseGeneration, lease.ProductId)));
        Assert.Equal(leases[0].EventId, NotificationOutboxContract.Decode(leases[0]).MessageId);
    }

    [Fact]
    public async Task Claiming_passes_over_an_event_that_another_transaction_holds()
    {
        await DrainAsync();
        var product = await test.Data.ProductAsync();
        await AppendAsync(product, 1);
        await AppendAsync(product, 2);
        await using var connection = await test.OpenAsync();
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await connection.ExecuteAsync("UPDATE dbo.NotificationOutboxV1 SET LastErrorCode=NULL WHERE ProductId=@Id AND AggregateId=1", product, transaction);
            Assert.Equal(2, Assert.Single(await Store.ClaimAsync(10, default).WaitAsync(TimeSpan.FromSeconds(4))).AggregateId);
        }
        Assert.Equal(1, Assert.Single(await Store.ClaimAsync(10, default)).AggregateId);
    }

    [Fact]
    public async Task Expired_lease_goes_to_the_next_dispatcher_and_the_old_one_can_no_longer_finish()
    {
        await DrainAsync();
        var product = await test.Data.ProductAsync();
        await AppendAsync(product, 1);
        var first = Assert.Single(await Store.ClaimAsync(5, default));
        Assert.Empty(await Store.ClaimAsync(5, default));
        Assert.InRange(await SecondsLeftAsync("LeaseUntil", product), 50, 61);

        await ExpireAsync(product);
        Assert.False(await Store.CompleteAsync(first, default)); // too late, even before somebody else takes it
        var second = Assert.Single(await Store.ClaimAsync(5, default));
        Assert.Equal((2, 2L), (second.AttemptCount, second.LeaseGeneration));
        Assert.False(await Store.CompleteAsync(first, default));
        Assert.False(await Store.RetryAsync(first, "delivery_or_ack_unknown", false, default));

        Assert.True(await Store.RetryAsync(second, "delivery_or_ack_unknown", false, default));
        Assert.Empty(await Store.ClaimAsync(5, default)); // waits for the backoff
        Assert.InRange(await SecondsLeftAsync("AvailableAt", product), 1, 301);
        await test.Data.ExecuteAsync("UPDATE dbo.NotificationOutboxV1 SET AvailableAt=@past WHERE ProductId=@Id", new { product.Id, past = DateTime.UtcNow.AddMinutes(-1) });
        Assert.True(await Store.CompleteAsync(Assert.Single(await Store.ClaimAsync(5, default)), default));
        Assert.Empty(await Store.ClaimAsync(5, default));
    }

    [Fact]
    public async Task Event_without_attempts_left_waits_for_a_person()
    {
        await DrainAsync();
        var product = await test.Data.ProductAsync();
        await AppendAsync(product, 1);
        await Store.ClaimAsync(1, default);
        await ExpireAsync(product);
        await test.Data.ExecuteAsync("UPDATE dbo.NotificationOutboxV1 SET AttemptCount=8 WHERE ProductId=@Id", product);
        Assert.Empty(await Store.ClaimAsync(5, default));
        Assert.Equal("3attempt_budget", await test.Data.ScalarAsync<string>("SELECT CONCAT(State,LastErrorCode)" + Mine, product));

        await AppendAsync(product, 2);
        Assert.True(await Store.RetryAsync(Assert.Single(await Store.ClaimAsync(5, default)), "payload_contract", true, default));
        Assert.Equal(2, await test.Data.ScalarAsync<int>("SELECT COUNT(*)" + Mine + " AND State=3", product));
        Assert.Equal(HealthStatus.Degraded, await ReadinessAsync());
    }

    [Fact]
    public async Task Readiness_reports_a_missing_table()
    {
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await NotificationOutboxSchema.RequireAsync(connection, transaction, default);
        await connection.ExecuteAsync(test.IsPostgreSql
            ? "ALTER TABLE dbo.NotificationOutboxV1 DROP CONSTRAINT CK_NotificationOutboxV1_State"
            : "ALTER TABLE dbo.NotificationOutboxV1 NOCHECK CONSTRAINT CK_NotificationOutboxV1_State", transaction: transaction);
        await Assert.ThrowsAsync<NotificationOutboxUnavailableException>(() => NotificationOutboxSchema.RequireAsync(connection, transaction, default));
    }

    [Fact]
    public async Task Redelivered_notification_reaches_each_recipient_once()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var outsider = await test.Data.UserAsync();
        var service = Delivery(test.Configuration);
        var message = new CreateNotificationMessage { UserIds = [member, outsider], ProductId = product.Id, Title = "Başlık", Content = "ığüşöç", ActionUrl = "/crm/x" };
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => service.SendNotificationAsync(message)));

        var repository = new MessageRepository(test.Configuration);
        var saved = Assert.Single(await repository.GetUserMessagesAsync(member, unreadOnly: true, 10));
        Assert.Equal(("Başlık", "ığüşöç", $"/crm/x?productId={product.Id}", false), (saved.title, saved.content, saved.actionUrl, saved.isRead));
        Assert.Empty(await repository.GetUserMessagesAsync(outsider, false, 10));

        await service.SendNotificationAsync(new CreateNotificationMessage { ProductId = product.Id, Title = "Herkese", Content = "x" });
        Assert.Equal(2, await repository.GetUnreadCountAsync(member));
        Assert.Equal(1, await repository.GetUnreadCountAsync(product.OwnerUserId));
        Assert.Single(await repository.GetUserMessagesAsync(member, false, 1)); // the limit

        Assert.True(await repository.MessageBelongsToUserAsync(saved.id, member));
        Assert.False(await repository.MessageBelongsToUserAsync(saved.id, outsider));
        Assert.True(await repository.MarkAsReadAsync(saved.id));
        Assert.Equal(1, await repository.MarkAllAsReadAsync(member));
        Assert.True(await repository.DeleteAsync(saved.id));
        Assert.Single(await repository.GetUserMessagesAsync(member, false, 10));
        await Assert.ThrowsAsync<MessageDeliveryException>(() => service.SendNotificationAsync(message with { MessageId = Guid.NewGuid(), Title = new string('x', 500) }));
    }

    [Fact]
    public async Task Task_assignment_travels_through_the_outbox_to_its_recipient()
    {
        await DrainAsync();
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await test.Data.TaskAsync(product, "Rapor");
        await test.Data.ExecuteAsync("UPDATE dbo.Tasks SET AssigneeId=@member WHERE Id=@taskId", new { member, taskId });
        await InTransactionAsync(async (connection, transaction) =>
        {
            Assert.True(await PersonalWorkOutbox.AssignmentAsync(_outbox, connection, transaction, product.Id, taskId, product.OwnerUserId, null, member, "r1"));
            await PersonalWorkOutbox.DeletedAuditAsync(_outbox, connection, transaction, product.Id, taskId, "r2");
        });

        var leases = await Store.ClaimAsync(5, default);
        Assert.Equal(["task-assigned", "task-deleted-audit"], leases.Select(lease => lease.EventType).Order());
        var message = NotificationOutboxContract.Decode(leases.Single(lease => lease.EventType == "task-assigned"));
        await Delivery(_outbox).SendNotificationAsync(message);
        await Delivery(_outbox).SendNotificationAsync(message);
        Assert.Equal("Rapor", Assert.Single(await new MessageRepository(_outbox).GetUserMessagesAsync(member, false, 5)).content);

        // Neither changed content nor a message that hides its outbox row is accepted.
        await Assert.ThrowsAsync<MessageDeliveryException>(() => Delivery(_outbox).SendNotificationAsync(message with { Content = "başka" }));
        await Assert.ThrowsAsync<MessageDeliveryException>(() => Delivery(_outbox).SendNotificationAsync(message with { Outbox = null }));

        await using var direct = await test.OpenAsync();
        Assert.True(await PersonalWorkNotifications.CanDeliverAsync(direct, member, "task-assigned", message.ActionUrl));
        Assert.False(await PersonalWorkNotifications.CanDeliverAsync(direct, member, "task-unassigned", message.ActionUrl));
        Assert.True(await PersonalWorkNotifications.CanDeliverAsync(direct, product.OwnerUserId, "task-unassigned", message.ActionUrl));
        Assert.False(await PersonalWorkNotifications.CanDeliverAsync(direct, await test.Data.UserAsync(), "task-assigned", message.ActionUrl));
    }

    [Fact]
    public async Task Mention_travels_through_the_outbox_only_to_a_member_of_the_conversation()
    {
        await DrainAsync();
        var chat = new ChatServices(_outbox);
        var scene = await ChatScene.CreateAsync(test, chat);
        await chat.Sender.SendAsync(
            scene.Owner,
            new SendMessageDto { GroupId = scene.GroupId, Message = "@" + scene.Member.Username, ClientMessageId = "m", IdempotencyVersion = 1 },
            default);
        var message = NotificationOutboxContract.Decode(Assert.Single(await Store.ClaimAsync(5, default)));

        await test.Data.ExecuteAsync("DELETE FROM dbo.ChatGroupMembers WHERE GroupId=@GroupId AND UserId=@UserId", new { scene.GroupId, scene.Member.UserId });
        await Delivery(_outbox).SendNotificationAsync(message);
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages WHERE User_ID=@UserId", scene.Member));
        await test.Data.ExecuteAsync(
            "INSERT INTO dbo.ChatGroupMembers (GroupId, UserId, JoinedAt) VALUES (@GroupId, @UserId, @now)",
            new { scene.GroupId, scene.Member.UserId, now = DateTime.Now });
        await Delivery(_outbox).SendNotificationAsync(message);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages WHERE User_ID=@UserId", scene.Member));
    }

    [Fact]
    public async Task Ticket_replies_assignments_and_watched_changes_are_told_to_those_who_may_see_them()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await test.Data.TaskAsync(product, "İzlenen");
        var ticketId = await test.Data.InsertAsync(
            "INSERT INTO dbo.Support_Tickets (Product_ID, Title, Created_By, Is_Deleted) VALUES (@Id, 'x', @member, 0)",
            new { product.Id, member },
            "ID");
        foreach (var userId in new[] { member, product.OwnerUserId, await test.Data.UserAsync() })
            await test.Data.ExecuteAsync("INSERT INTO dbo.TaskWatchers (TaskId, UserId) VALUES (@taskId, @userId)", new { taskId, userId });

        await using var connection = await test.OpenAsync();
        var url = $"/crm/support-tickets/{ticketId}?productId={product.Id}";
        Assert.True(await PersonalWorkNotifications.CanDeliverAsync(connection, member, "ticket-reply", url));
        Assert.False(await PersonalWorkNotifications.CanDeliverAsync(connection, product.OwnerUserId, "ticket-reply", url));

        var dispatcher = new RecordingDispatcher();
        await TaskWatcherNotifications.NotifyAsync(connection, dispatcher, NullLogger.Instance, taskId, product.OwnerUserId, TaskWatcherNotifications.CommentKind);
        await PersonalWorkNotifications.AssignmentCommittedAsync(connection, dispatcher, NullLogger.Instance, product.Id, taskId, product.OwnerUserId, null, member);
        Assert.Equal([(member, "task-watch-comment"), (member, "task-assigned")], dispatcher.Messages.Select(message => (message.UserIds.Single(), message.Icon!)));
    }

    [Fact]
    public async Task Ticket_reply_is_bound_to_its_ticket_when_support_operations_are_on()
    {
        var configuration = test.ConfigurationWith(("SupportOperations:Enabled", "true"));
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var ticketId = await test.Data.InsertAsync(
            "INSERT INTO dbo.Support_Tickets (Product_ID, Title, Created_By, Is_Deleted) VALUES (@Id, 'x', @member, 0)",
            new { product.Id, member },
            "ID");
        await test.Data.ExecuteAsync("INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@AccountId, @member, 'member')", new { product.AccountId, member });
        var reply = new CreateNotificationMessage
        {
            UserIds = [member, product.OwnerUserId],
            Title = "t",
            Content = "c",
            Icon = "ticket-reply",
            ActionUrl = $"/crm/support-tickets/{ticketId}?productId={product.Id}"
        };
        await Delivery(configuration).SendNotificationAsync(reply);
        await Delivery(configuration).SendNotificationAsync(reply with { MessageId = Guid.NewGuid(), ActionUrl = $"/crm/support-tickets/{int.MaxValue}?productId={product.Id}" });
        var saved = Assert.Single(await new MessageRepository(configuration).GetUserMessagesAsync(member, false, 5));
        Assert.Equal(ticketId, await test.Data.ScalarAsync<int>("SELECT SupportTicketId FROM dbo.Messages WHERE Message_ID=@id", new { saved.id }));
        Assert.Equal(["SupportNotificationsChanged"], _realtime.Methods);
    }

    private NotificationDeliveryService Delivery(IConfiguration configuration) => new(configuration, _realtime, NullLogger<NotificationDeliveryService>.Instance);

    private Task AppendAsync(TestProduct product, int aggregateId, string content = "ığüşöç") => InTransactionAsync((connection, transaction) =>
        NotificationOutboxStore.AppendAsync(connection, transaction, new(product.AccountId, product.Id, "task-assigned", aggregateId, "revision:1"),
            new CreateNotificationMessage
            {
                UserIds = [product.OwnerUserId],
                Title = "t",
                Content = content,
                Icon = "task-assigned",
                ActionUrl = $"/crm/products/{product.Id}/tasks/{aggregateId}"
            }));

    private async Task InTransactionAsync(Func<DbConnection, DbTransaction, Task> work)
    {
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginLockingTransactionAsync();
        await work(connection, transaction);
        await transaction.CommitAsync();
    }

    /// <summary>Events of other tests must not be claimed here.</summary>
    private Task DrainAsync() => test.Data.ExecuteAsync("""
        UPDATE dbo.NotificationOutboxV1
        SET State=2, CompletedAt=SYSUTCDATETIME(), LeaseOwner=NULL, LeaseUntil=NULL
        WHERE State<>2
        """);

    private Task<int> ExpireAsync(TestProduct product) => test.Data.ExecuteAsync(
        "UPDATE dbo.NotificationOutboxV1 SET LeaseUntil=@past WHERE ProductId=@Id AND State=1", new { product.Id, past = DateTime.UtcNow.AddSeconds(-1) });

    private async Task<double> SecondsLeftAsync(string column, TestProduct product)
        => ((await test.Data.ScalarAsync<DateTime>($"SELECT {column}" + Mine, product)) - DateTime.UtcNow).TotalSeconds;

    private async Task<HealthStatus> ReadinessAsync()
    {
        var registry = new WorkerReadinessRegistry(TimeProvider.System);
        using var progress = registry.Start(NotificationOutboxWorker.Name, TimeSpan.FromMinutes(1));
        progress.Begin();
        progress.Succeeded();
        await using var services = new ServiceCollection().AddSingleton(Store).BuildServiceProvider();
        var check = new NotificationOutboxReadinessCheck(_outbox, services.GetRequiredService<IServiceScopeFactory>(), registry);
        return (await check.CheckHealthAsync(new HealthCheckContext())).Status;
    }
}
