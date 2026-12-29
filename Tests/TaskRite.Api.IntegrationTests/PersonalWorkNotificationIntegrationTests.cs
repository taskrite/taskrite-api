using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.SupportTickets;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public class PersonalWorkNotificationIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    readonly SqlServerIntegrationFixture fixture;

    public PersonalWorkNotificationIntegrationTests(SqlServerIntegrationFixture fixture)
    {
        this.fixture = fixture;
    }

    TaskFieldMutationService Fields(INotificationDispatcher sink)
        => new(fixture.Configuration, new RecordingHubContext<GeneralHub>(), NullLogger<TaskFieldMutationService>.Instance, sink);

    async Task CleanNotifications(MobileTaskManagementFixture data)
    {
        await using var c = await fixture.OpenConnectionAsync();
        await c.ExecuteAsync(
            "DELETE FROM Messages WHERE User_ID IN @ids",
            new { ids = new[] { data.UserAId, data.UserBId, data.OutsiderUserId } });
    }

    [Fact]
    public async Task AssignmentAndRemovalArePersistedPersonallyAndRepeatedIdentityDoesNotNotify()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        var service = Fields(sink);
        try
        {
            var request = new UpdateTaskAssigneeRequest
            {
                AssigneeId = data.UserBId,
                AssigneePrincipalId = data.UserBPrincipalId,
                Assignee = "Mobile User B"
            };
            Assert.True((await service.UpdateAssigneeAsync(data.ExistingTaskId, data.UserAId, request)).Succeeded);
            Assert.True((await service.UpdateAssigneeAsync(data.ExistingTaskId, data.UserAId, request)).Succeeded);
            Assert.Single(sink.Messages);
            Assert.Equal(new[] { data.UserBId }, sink.Messages[0].UserIds);
            Assert.Equal(0, sink.Messages[0].ProductId);
            Assert.True(
                (await service.UpdateAssigneeAsync(
                    data.ExistingTaskId,
                    data.UserAId,
                    new()
                    {
                        AssigneeId = data.UserAId,
                        AssigneePrincipalId = data.UserAPrincipalId,
                        Assignee = "Mobile User A"
                    })).Succeeded);
            Assert.Equal("task-unassigned", sink.Messages.Last().Icon);
            await using var c = await fixture.OpenConnectionAsync();
            Assert.Equal(2, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE User_ID=@id", new { id = data.UserBId }));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE User_ID=@id", new { id = data.OutsiderUserId }));
        }
        finally
        {
            await CleanNotifications(data);
        }
    }

    [Fact]
    public async Task ClearingAssignmentRemovesBothIdentitiesAndNotifiesOnlyThePreviousAssignee()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        try
        {
            var service = Fields(sink);
            Assert.True(
                (await service.UpdateAssigneeAsync(
                    data.ExistingTaskId,
                    data.UserAId,
                    new()
                    {
                        AssigneeId = data.UserBId,
                        AssigneePrincipalId = data.UserBPrincipalId,
                        Assignee = "Mobile User B"
                    })).Succeeded);
            Assert.False((await service.UpdateAssigneeAsync(data.ExistingTaskId, data.OutsiderUserId, new())).Succeeded);
            Assert.Single(sink.Messages);
            Assert.True(
                (await service.UpdateAssigneeAsync(
                    data.ExistingTaskId,
                    data.UserAId,
                    new() { Assignee = "", AssigneeId = null, AssigneePrincipalId = null })).Succeeded);
            await using var c = await fixture.OpenConnectionAsync();
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM Tasks
                WHERE Id=@id AND Assignee='' AND AssigneeId IS NULL AND AssigneePrincipalId IS NULL
                """, new { id = data.ExistingTaskId }));
            Assert.Equal(2, sink.Messages.Count);
            Assert.Equal("task-unassigned", sink.Messages.Last().Icon);
            Assert.Equal(new[] { data.UserBId }, sink.Messages.Last().UserIds);
            Assert.True((await service.UpdateAssigneeAsync(data.ExistingTaskId, data.UserAId, new())).Succeeded);
            Assert.Equal(2, sink.Messages.Count);
        }
        finally
        {
            await CleanNotifications(data);
        }
    }

    [Fact]
    public async Task ConcurrentSameAssignmentHasOneProducerAndFailedMutationHasNone()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        try
        {
            var request = new UpdateTaskAssigneeRequest
            {
                AssigneeId = data.UserBId,
                AssigneePrincipalId = data.UserBPrincipalId,
                Assignee = "Mobile User B"
            };
            var results = await Task.WhenAll(
                Fields(sink).UpdateAssigneeAsync(data.ExistingTaskId, data.UserAId, request),
                Fields(sink).UpdateAssigneeAsync(data.ExistingTaskId, data.UserAId, request));
            Assert.All(results, r => Assert.True(r.Succeeded, r.Message));
            Assert.Single(sink.Messages);
            Assert.False((await Fields(sink).UpdateAssigneeAsync(data.ExistingTaskId, data.OutsiderUserId, request)).Succeeded);
            Assert.False(
                (await Fields(sink).UpdateAssigneeAsync(
                    data.ExistingTaskId,
                    data.UserAId,
                    new() { AssigneePrincipalId = int.MaxValue, Assignee = "invalid" })).Succeeded);
            Assert.Single(sink.Messages);
        }
        finally
        {
            await CleanNotifications(data);
        }
    }

    [Fact]
    public async Task DispatchFailureCannotFailCommittedAssignment()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        Assert.True(
            (await Fields(new FailingSink()).UpdateAssigneeAsync(
                data.ExistingTaskId,
                data.UserAId,
                new() { AssigneeId = data.UserBId, AssigneePrincipalId = data.UserBPrincipalId, Assignee = "Mobile User B" })).Succeeded);
        await using var c = await fixture.OpenConnectionAsync();
        Assert.Equal(
            data.UserBId,
            await c.ExecuteScalarAsync<int>("SELECT AssigneeId FROM Tasks WHERE Id=@id", new { id = data.ExistingTaskId }));
    }

    [Fact]
    public async Task QueuedRecipientIsRevalidatedForRevokedMembershipAndWrongProduct()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var url = $"/crm/products/{data.ProductAId}/tasks/{data.ExistingTaskId}";
        Assert.True(await PersonalWorkNotifications.CanDeliverAsync(c, data.UserAId, "task-assigned", url));
        Assert.False(await PersonalWorkNotifications.CanDeliverAsync(c, data.OutsiderUserId, "task-assigned", url));
        Assert.False(await PersonalWorkNotifications.CanDeliverAsync(
            c,
            data.UserAId,
            "task-assigned",
            $"/crm/products/{data.ProductBId}/tasks/{data.ExistingTaskId}"));
        await c.ExecuteAsync("""
            UPDATE Tasks
            SET AssigneeId=@userId
            WHERE Id=@id;
            UPDATE Product_Users
            SET IS_DELETED=1
            WHERE Product_ID=@product AND User_ID=@userId
            """, new { userId = data.UserBId, id = data.ExistingTaskId, product = data.ProductAId });
        Assert.False(await PersonalWorkNotifications.CanDeliverAsync(c, data.UserBId, "task-assigned", url));
    }

    [Fact]
    public async Task CreateAndGeneralUpdateUseTheSamePersonalCommitBoundary()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        var command = new TaskCommandService(
            fixture.Configuration,
            new RecordingHubContext<GeneralHub>(),
            NullLogger<TaskCommandService>.Instance,
            sink);
        int created = 0;
        try
        {
            var result = await command.CreateTaskAsync(
                new()
                {
                    ProductId = data.ProductAId,
                    Title = "Notification test",
                    ProductColumnId = data.TodoColumnId,
                    Priority = "medium",
                    Assignee = "Mobile User B",
                    AssigneeId = data.UserBId,
                    AssigneePrincipalId = data.UserBPrincipalId
                },
                data.UserAId);
            Assert.True(result.Succeeded, result.Message);
            created = result.Value!.id;
            Assert.Equal("task-assigned", Assert.Single(sink.Messages).Icon);
            Assert.True(
                (await command.UpdateTaskAsync(
                    created,
                    new()
                    {
                        Title = "Updated notification test",
                        ProductColumnId = data.TodoColumnId,
                        Priority = "medium",
                        Assignee = "Mobile User A",
                        AssigneeId = data.UserAId,
                        AssigneePrincipalId = data.UserAPrincipalId
                    },
                    data.UserAId)).Succeeded);
            Assert.Equal("task-unassigned", sink.Messages.Last().Icon);
            Assert.Equal(2, sink.Messages.Count);
        }
        finally
        {
            await CleanNotifications(data);
            if (created > 0)
            {
                await using var c = await fixture.OpenConnectionAsync();
                await c.ExecuteAsync(
                    "DELETE FROM Task_History WHERE Task_ID=@created; DELETE FROM Tasks WHERE Id=@created",
                    new { created });
            }
        }
    }

    [Fact]
    public async Task TicketReplyPersistsOnlyForCurrentOwnerWithoutReplyContentAndSkipsSelfAndRevokedOwner()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var ticket = await c.ExecuteScalarAsync<int>("""
            INSERT INTO Support_Tickets(Product_ID,Title,Created_By,Assigned_To,Status,Priority,Is_Deleted)
            VALUES(@product,'Synthetic ticket',@owner,@actor,'open','medium',0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { product = data.ProductAId, owner = data.UserBId, actor = data.UserAId });
        var repo = new SupportTicketResponseRepository(fixture.Configuration, sink, NullLogger<SupportTicketResponseRepository>.Instance);
        try
        {
            Assert.True(await repo.CanAccessTicketAsync(data.ProductAId, ticket, data.UserAId));
            await repo.AddResponseAsync(
                data.ProductAId,
                ticket,
                data.UserAId,
                "Private reply must not enter notification",
                new TicketActorContext());
            var message = Assert.Single(sink.Messages);
            Assert.Equal(new[] { data.UserBId }, message.UserIds);
            Assert.Equal(0, message.ProductId);
            Assert.Equal("ticket-reply", message.Icon);
            Assert.DoesNotContain("Private reply", message.Content);
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE User_ID=@id", new { id = data.UserBId }));
            Assert.False(await repo.CanAccessTicketAsync(data.ProductAId, ticket, data.OutsiderUserId));
            Assert.False(await repo.CanAccessTicketAsync(data.ProductBId, ticket, data.UserBId));
            var failureRepo = new SupportTicketResponseRepository(fixture.Configuration, new FailingSink());
            Assert.True(
                await failureRepo.AddResponseAsync(
                    data.ProductAId,
                    ticket,
                    data.UserAId,
                    "commit despite failed delivery",
                    new TicketActorContext()) > 0);
            await repo.AddResponseAsync(data.ProductAId, ticket, data.UserBId, "self reply", new TicketActorContext());
            Assert.Single(sink.Messages);
            await c.ExecuteAsync(
                "UPDATE Product_Users SET IS_DELETED=1 WHERE Product_ID=@product AND User_ID=@user",
                new { product = data.ProductAId, user = data.UserBId });
            await repo.AddResponseAsync(data.ProductAId, ticket, data.UserAId, "after revocation", new TicketActorContext());
            Assert.Single(sink.Messages);
            Assert.False(await PersonalWorkNotifications.CanDeliverAsync(c, data.OutsiderUserId, "ticket-reply", message.ActionUrl));
        }
        finally
        {
            await CleanNotifications(data);
            await c.ExecuteAsync("""
                DELETE FROM Support_Ticket_Responses
                WHERE Ticket_ID=@ticket;
                DELETE FROM Support_Ticket_History
                WHERE Ticket_ID=@ticket;
                DELETE FROM Support_Tickets
                WHERE ID=@ticket
                """, new { ticket });
        }
    }

    [Fact]
    public async Task TaskHistoryFailureRollsBackAssignmentAndDoesNotDispatch()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var constraint = "NotificationRollback_" + Guid.NewGuid().ToString("N");
        await c.ExecuteAsync(
            $"ALTER TABLE Task_History WITH NOCHECK ADD CONSTRAINT [{constraint}] CHECK (Task_ID <> {data.ExistingTaskId})");
        try
        {
            var result = await Fields(sink).UpdateAssigneeAsync(
                data.ExistingTaskId,
                data.UserAId,
                new() { AssigneeId = data.UserBId, AssigneePrincipalId = data.UserBPrincipalId, Assignee = "Mobile User B" });
            Assert.False(result.Succeeded);
            Assert.Empty(sink.Messages);
            Assert.Equal(
                data.UserAId,
                await c.ExecuteScalarAsync<int>("SELECT AssigneeId FROM Tasks WHERE Id=@id", new { id = data.ExistingTaskId }));
        }
        finally
        {
            await c.ExecuteAsync($"ALTER TABLE Task_History DROP CONSTRAINT [{constraint}]");
            await CleanNotifications(data);
        }
    }

    [Fact]
    public async Task TicketHistoryFailureRollsBackResponseAndWrongProductCannotInsert()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var ticket = await c.ExecuteScalarAsync<int>("""
            INSERT INTO Support_Tickets(Product_ID,Title,Created_By,Is_Deleted)
            VALUES(@product,'Rollback fixture',@owner,0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { product = data.ProductAId, owner = data.UserBId });
        var constraint = "NotificationRollback_" + Guid.NewGuid().ToString("N");
        var repo = new SupportTicketResponseRepository(fixture.Configuration, sink);
        await c.ExecuteAsync(
            $"ALTER TABLE Support_Ticket_History WITH NOCHECK ADD CONSTRAINT [{constraint}] CHECK (Ticket_ID <> {ticket})");
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => repo.AddResponseAsync(
                data.ProductAId,
                ticket,
                data.UserAId,
                "Should roll back",
                new TicketActorContext()));
            Assert.Empty(sink.Messages);
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Support_Ticket_Responses WHERE Ticket_ID=@ticket", new { ticket }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.AddResponseAsync(
                data.ProductBId,
                ticket,
                data.OutsiderUserId,
                "wrong product",
                new TicketActorContext()));
            Assert.Empty(sink.Messages);
        }
        finally
        {
            await c.ExecuteAsync($"ALTER TABLE Support_Ticket_History DROP CONSTRAINT [{constraint}]");
            await CleanNotifications(data);
            await c.ExecuteAsync("DELETE FROM Support_Tickets WHERE ID=@ticket", new { ticket });
        }
    }

    [Fact]
    public async Task PreviousHumanPrincipalIsUsedWhenLegacyAssigneeIdIsMissing()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        await c.ExecuteAsync(
            "UPDATE Tasks SET AssigneeId=NULL,AssigneePrincipalId=@principal WHERE Id=@id",
            new { principal = data.UserBPrincipalId, id = data.ExistingTaskId });
        try
        {
            Assert.True(
                (await Fields(sink).UpdateAssigneeAsync(
                    data.ExistingTaskId,
                    data.UserAId,
                    new()
                    {
                        AssigneeId = data.UserAId,
                        AssigneePrincipalId = data.UserAPrincipalId,
                        Assignee = "Mobile User A"
                    })).Succeeded);
            var notification = Assert.Single(sink.Messages);
            Assert.Equal("task-unassigned", notification.Icon);
            Assert.Equal(new[] { data.UserBId }, notification.UserIds);
        }
        finally
        {
            await CleanNotifications(data);
        }
    }

    [Fact]
    public async Task TicketToTaskConversionHasOnePersonalAssignmentProducerAfterCommit()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        var sink = new PersistingSink(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var ticket = await c.ExecuteScalarAsync<int>("""
            INSERT INTO Support_Tickets(Product_ID,Title,Created_By,Assigned_To,Is_Deleted)
            VALUES(@product,'Conversion fixture',@owner,@actor,0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { product = data.ProductAId, owner = data.UserBId, actor = data.UserAId });
        int task = 0;
        try
        {
            var repo = new SupportTicketTaskConversionRepository(fixture.Configuration, sink);
            var source = await repo.GetTicketAsync(data.ProductAId, ticket);
            Assert.NotNull(source);
            var result = await repo.ConvertAsync(
                data.ProductAId,
                ticket,
                data.UserAId,
                new()
                {
                    Title = "Converted task",
                    ProductColumnId = data.TodoColumnId,
                    Priority = "medium",
                    Assignee = "Mobile User B",
                    AssigneeId = data.UserBId,
                    AssigneePrincipalId = data.UserBPrincipalId
                },
                source!);
            task = result.TaskId;
            var message = Assert.Single(sink.Messages);
            Assert.Equal("task-assigned", message.Icon);
            Assert.Equal(new[] { data.UserBId }, message.UserIds);
            Assert.Equal(0, message.ProductId);
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE User_ID=@id", new { id = data.UserBId }));
        }
        finally
        {
            await CleanNotifications(data);
            await c.ExecuteAsync("""
                DELETE FROM SupportTicketTaskLinks
                WHERE TicketId=@ticket;
                DELETE FROM Support_Ticket_History
                WHERE Ticket_ID=@ticket;
                DELETE FROM Support_Tickets
                WHERE ID=@ticket;
                DELETE FROM Task_History
                WHERE Task_ID=@task;
                DELETE FROM Tasks
                WHERE Id=@task
                """, new { ticket, task });
        }
    }

    sealed class FailingSink : INotificationDispatcher
    {
        public Task DispatchAsync(CreateNotificationMessage m, CancellationToken ct = default)
            => throw new InvalidOperationException("synthetic delivery failure");
    }

    sealed class PersistingSink : INotificationDispatcher
    {
        readonly NotificationDeliveryService delivery;
        public List<CreateNotificationMessage> Messages = new();

        public PersistingSink(SqlServerIntegrationFixture fixture)
        {
            delivery = new(fixture.Configuration, new RecordingHubContext<GeneralHub>(), NullLogger<NotificationDeliveryService>.Instance);
        }

        public async Task DispatchAsync(CreateNotificationMessage m, CancellationToken ct = default)
        {
            lock (Messages)
                Messages.Add(m);
            await delivery.SendNotificationAsync(m, ct);
        }
    }
}
