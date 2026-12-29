using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.DeliveryControl;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Requires existing native isolation contract plus the reviewed follow-up schema in its owned test DB.
// Tests deliberately do not apply a migration or start a notification dispatcher.
public sealed class DeliveryFollowupSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    private IConfiguration Configuration()
        => new ConfigurationBuilder().AddConfiguration(fixture.Configuration).AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DeliveryControl:FollowUps:Enabled"] = "true",
            ["Notifications:TransactionalOutbox:Enabled"] = "true"
        }).Build();

    private async Task Setup(MobileTaskManagementFixture data)
    {
        await using var c = await fixture.OpenConnectionAsync();
        if (await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.tables
            WHERE name IN ('DeliveryFollowups','DeliveryFollowupEvents','NotificationOutboxV1')
            """) != 3)
            throw new InvalidOperationException(
                "Follow-up integration requires the explicitly approved schema in the owned test database.");
        await c.ExecuteAsync("""
            IF NOT EXISTS(SELECT 1 FROM Product_User_Permissions WHERE Product_ID=@product AND User_ID=@user)
              INSERT Product_User_Permissions(Product_ID,User_ID,Can_Access_Delivery_Control) VALUES(@product,@user,1);
            ELSE UPDATE Product_User_Permissions SET Can_Access_Delivery_Control=1 WHERE Product_ID=@product AND User_ID=@user;
            """, new { product = data.ProductAId, user = data.UserAId });
        // Assign to a real, authorized human using the normal task mutation path.
        var service = new TaskFieldMutationService(
            fixture.Configuration,
            new RecordingHubContext<GeneralHub>(),
            NullLogger<TaskFieldMutationService>.Instance);
        Assert.True(
            (await service.UpdateAssigneeAsync(
                data.ExistingTaskId,
                data.UserAId,
                new() { AssigneeId = data.UserBId, AssigneePrincipalId = data.UserBPrincipalId, Assignee = "User B" })).Succeeded);
    }

    private async Task Cleanup(MobileTaskManagementFixture data)
    {
        await using var c = await fixture.OpenConnectionAsync();
        await c.ExecuteAsync("""
            DELETE e FROM dbo.DeliveryFollowupEvents e JOIN dbo.DeliveryFollowups f ON f.Id=e.FollowupId WHERE f.ProductId=@product;
            DELETE FROM dbo.DeliveryFollowups WHERE ProductId=@product;
            DELETE FROM dbo.NotificationOutboxV1
            WHERE ProductId=@product AND EventType IN ('delivery-followup-request','delivery-followup-reminder');
            """, new { product = data.ProductAId });
    }

    private DeliveryFollowupService Service(int user, IDeliveryFollowupOutbox? outbox = null)
        => new(Configuration(), new Actor(user), outbox);

    private static CreateDeliveryFollowup Request(MobileTaskManagementFixture data, Guid? operation = null)
        => new() { WorkType = "Task", WorkId = data.ExistingTaskId, OperationId = operation ?? Guid.NewGuid() };

    [Fact]
    public async Task DuplicateAndConcurrentRequestsHaveOneOutstandingRowAndOneOutboxIntent()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await Setup(data);
        try
        {
            var request = Request(data);
            var service = Service(data.UserAId);
            var simultaneous = await Task.WhenAll(
                Service(data.UserAId).CreateAsync(data.ProductAId, request, default),
                Service(data.UserAId).CreateAsync(data.ProductAId, request, default));
            Assert.Equal(simultaneous[0].Id, simultaneous[1].Id);
            var row = simultaneous[0];
            Assert.Equal(row.Id, (await service.CreateAsync(data.ProductAId, request, default)).Id);
            var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                try
                {
                    await Service(data.UserAId).CreateAsync(data.ProductAId, Request(data), default);
                    return 200;
                }
                catch (DeliveryFollowupException ex)
                {
                    return ex.StatusCode;
                }
            }));
            Assert.All(outcomes, status => Assert.Equal(409, status));
            await using var c = await fixture.OpenConnectionAsync();
            Assert.Equal(
                1,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM DeliveryFollowups WHERE ProductId=@p AND Status='awaitingResponse'",
                    new { p = data.ProductAId }));
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM NotificationOutboxV1
                WHERE ProductId=@p AND EventType='delivery-followup-request'
                """, new { p = data.ProductAId }));
        }
        finally
        {
            await Cleanup(data);
        }
    }

    [Fact]
    public async Task ReminderAnswerCancelAndCrossProductPermissionsAreEnforced()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await Setup(data);
        try
        {
            var service = Service(data.UserAId);
            var row = await service.CreateAsync(data.ProductAId, Request(data), default);
            var cooldown = await Assert.ThrowsAsync<DeliveryFollowupException>(() => service.ActAsync(
                data.ProductAId,
                row.Id,
                "remind",
                new() { OperationId = Guid.NewGuid() },
                default));
            Assert.Equal(429, cooldown.StatusCode);
            Assert.Equal(
                404,
                (await Assert.ThrowsAsync<DeliveryFollowupException>(() => Service(data.OutsiderUserId).ActAsync(
                    data.ProductAId,
                    row.Id,
                    "answer",
                    new() { OperationId = Guid.NewGuid(), Text = "guess" },
                    default))).StatusCode);
            Assert.Equal(
                404,
                (await Assert.ThrowsAsync<DeliveryFollowupException>(() => service.ActAsync(
                    data.ProductBId,
                    row.Id,
                    "cancel",
                    new() { OperationId = Guid.NewGuid() },
                    default))).StatusCode);
            await using var c = await fixture.OpenConnectionAsync();
            await c.ExecuteAsync("UPDATE DeliveryFollowups SET RequestedAt=DATEADD(hour,-2,RequestedAt) WHERE Id=@id", new { id = row.Id });
            var reminder = new DeliveryFollowupAction { OperationId = Guid.NewGuid() };
            await service.ActAsync(data.ProductAId, row.Id, "remind", reminder, default);
            await service.ActAsync(data.ProductAId, row.Id, "remind", reminder, default);
            var answer = new DeliveryFollowupAction { OperationId = Guid.NewGuid(), Text = "Ready tomorrow" };
            var answered = await Service(data.UserBId).ActAsync(data.ProductAId, row.Id, "answer", answer, default);
            Assert.Equal("answered", answered.Status);
            Assert.NotNull(answered.ResponseReferenceId);
            Assert.Equal(
                answered.ResponseReferenceId,
                (await Service(data.UserBId).ActAsync(data.ProductAId, row.Id, "answer", answer, default)).ResponseReferenceId);
            var next = await service.CreateAsync(data.ProductAId, Request(data), default);
            Assert.Equal(
                "cancelled",
                (await service.ActAsync(data.ProductAId, next.Id, "cancel", new() { OperationId = Guid.NewGuid() }, default)).Status);
        }
        finally
        {
            await Cleanup(data);
        }
    }

    [Fact]
    public async Task OutboxFailureRollsBackRequestAndReassignmentCancelsOldRecipient()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await Setup(data);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Service(data.UserAId, new FailingOutbox()).CreateAsync(
                data.ProductAId,
                Request(data),
                default));
            Assert.Empty(await Service(data.UserAId).ListAsync(data.ProductAId, "Task", data.ExistingTaskId, default));
            var row = await Service(data.UserAId).CreateAsync(data.ProductAId, Request(data), default);
            var fields = new TaskFieldMutationService(
                fixture.Configuration,
                new RecordingHubContext<GeneralHub>(),
                NullLogger<TaskFieldMutationService>.Instance);
            Assert.True(
                (await fields.UpdateAssigneeAsync(
                    data.ExistingTaskId,
                    data.UserAId,
                    new() { AssigneeId = data.UserAId, AssigneePrincipalId = data.UserAPrincipalId, Assignee = "User A" })).Succeeded);
            Assert.Equal(
                "cancelled",
                Assert.Single(await Service(data.UserAId).ListAsync(data.ProductAId, "Task", data.ExistingTaskId, default)).Status);
        }
        finally
        {
            await Cleanup(data);
        }
    }

    private sealed class Actor(int id) : ICurrentUserService
    {
        public int UserId => id;
        public bool IsAuthenticated => true;
    }

    private sealed class FailingOutbox : IDeliveryFollowupOutbox
    {
        public Task AppendAsync(
            System.Data.Common.DbConnection c,
            System.Data.Common.DbTransaction tx,
            DeliveryFollowup request,
            string kind,
            Guid operation,
            CancellationToken ct)
            => throw new InvalidOperationException("synthetic_outbox_failure");
    }
}
