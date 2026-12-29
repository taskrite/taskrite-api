using Dapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Messages.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Messages;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class NotificationRecipientTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Theory]
    [InlineData("active", true)]
    [InlineData("inactive-member", false)]
    [InlineData("deleted-member", false)]
    [InlineData("inactive-role", false)]
    [InlineData("closed-product", false)]
    [InlineData("inactive-user", false)]
    [InlineData("deleted-user", false)]
    public async Task Queued_target_is_checked_at_delivery_without_expanding_and_inbox_is_filtered(string state, bool allowed)
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        await using var c = await sql.OpenConnectionAsync();
        var hub = new InboxHub();
        var service = new NotificationDeliveryService(
            host.Configuration,
            new GeneralHubRealtimeNotifier(hub),
            NullLogger<NotificationDeliveryService>.Instance);
        var title = "recipient-" + Guid.NewGuid().ToString("N");
        // First persist an authorized historical notification, then revoke before the queued one delivers.
        var queued = new CreateNotificationMessage
        {
            UserIds = [d.MemberAUserId],
            ProductId = d.ProductAId,
            Title = title,
            Content = "synthetic task title",
            Icon = "calendar-clock",
            ActionUrl = $"/tasks?productId={d.ProductAId}&taskId=1"
        };
        try
        {
            await service.SendNotificationAsync(queued);
            Assert.Equal(1, hub.Pushes);
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE Title=@title", new { title }));
            if (state == "inactive-member")
                await c.ExecuteAsync(
                    "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
                    new { p = d.ProductAId, u = d.MemberAUserId });
            if (state == "deleted-member")
                await c.ExecuteAsync(
                    "UPDATE Product_Users SET IS_DELETED=1 WHERE Product_ID=@p AND User_ID=@u",
                    new { p = d.ProductAId, u = d.MemberAUserId });
            if (state == "inactive-role")
                await c.ExecuteAsync("UPDATE ProductRoles SET IsActive=0 WHERE Id=5");
            if (state == "closed-product")
                await c.ExecuteAsync("UPDATE Products SET Status=0 WHERE ID=@p", new { p = d.ProductAId });
            if (state == "inactive-user")
                await c.ExecuteAsync("UPDATE Users SET Is_Active=0 WHERE ID=@u", new { u = d.MemberAUserId });
            if (state == "deleted-user")
                await c.ExecuteAsync("UPDATE Users SET Is_Delete=1 WHERE ID=@u", new { u = d.MemberAUserId });
            await service.SendNotificationAsync(queued with { MessageId = Guid.NewGuid() });
            Assert.Equal(allowed ? 2 : 1, hub.Pushes);
            Assert.Equal(
                allowed ? 2 : 1,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE Title=@title", new { title }));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM Messages WHERE Title=@title AND User_ID<>@u",
                    new { title, u = d.MemberAUserId }));
            var inbox = new MessageRepository(host.Configuration);
            Assert.Equal(allowed ? 2 : 0, (await inbox.GetUserMessagesAsync(d.MemberAUserId, false, 100)).Count(m => m.title == title));
            // Hidden history remains physically intact.
            Assert.Equal(
                allowed ? 2 : 1,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE Title=@title", new { title }));
        }
        finally
        {
            await c.ExecuteAsync("DELETE Messages WHERE Title=@title; UPDATE ProductRoles SET IsActive=1 WHERE Id=5", new { title });
        }
    }

    [Fact]
    public async Task Empty_audience_broadcast_includes_canonical_owner_manager_and_only_active_members()
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        await using var c = await sql.OpenConnectionAsync();
        var hub = new InboxHub();
        var service = new NotificationDeliveryService(
            host.Configuration,
            new GeneralHubRealtimeNotifier(hub),
            NullLogger<NotificationDeliveryService>.Instance);
        var title = "recipient-broadcast-" + Guid.NewGuid().ToString("N");
        try
        {
            await c.ExecuteAsync("""
                UPDATE Product_Users
                SET Status=0
                WHERE Product_ID=@p;
                UPDATE Products
                SET Manager_User_ID=@manager
                WHERE ID=@p
                """, new { p = d.ProductAId, manager = d.ViewerAUserId });
            await service.SendNotificationAsync(new()
            {
                ProductId = d.ProductAId,
                Title = title,
                Content = "synthetic",
                Icon = "calendar-clock"
            });
            Assert.Equal(
                new[] { d.ManagerAUserId, d.ViewerAUserId }.Order(),
                (await c.QueryAsync<int>("SELECT User_ID FROM Messages WHERE Title=@title ORDER BY User_ID", new { title })).Order());
            Assert.Equal(2, hub.Pushes);
            // A genuine personal invitation/system message stays deliverable without product membership.
            await service.SendNotificationAsync(new()
            {
                UserIds = [d.OutsiderBUserId],
                Title = title + "-personal",
                Icon = "users",
                ActionUrl = "/crm/products"
            });
            Assert.Equal(3, hub.Pushes);
            Assert.Contains(
                await new MessageRepository(host.Configuration).GetUserMessagesAsync(d.OutsiderBUserId, false, 100),
                m => m.title == title + "-personal");
        }
        finally
        {
            await c.ExecuteAsync("DELETE Messages WHERE Title=@title OR Title=@personal", new { title, personal = title + "-personal" });
        }
    }

    [Fact]
    public async Task Actual_SignalR_user_delivery_rechecks_membership_at_the_lifetime_boundary()
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        await using var wire = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await wire.InvokeAsync("JoinProductGroup", d.ProductAId);
        await using var c = await sql.OpenConnectionAsync();
        await c.ExecuteAsync(
            "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
            new { p = d.ProductAId, u = d.MemberAUserId });
        var marker = Guid.NewGuid().ToString("N");
        await host.Hub.Clients.User(d.MemberAUserId.ToString()).SendAsync("ReceiveNotification", new NotificationDto
        {
            Title = marker,
            Content = "must not reach the wire",
            Icon = "calendar-clock",
            ActionUrl = $"/tasks?productId={d.ProductAId}"
        });
        await host.BarrierAsync(wire, marker);
        Assert.False(wire.Has("ReceiveNotification", marker));
    }

    [Fact]
    public async Task Historical_scope_parser_rejects_ambiguity_and_uses_ascii_key_case_independent_of_turkish_catalog()
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        await using var c = await sql.OpenConnectionAsync();
        var title = "recipient-scope-" + Guid.NewGuid().ToString("N");
        var urls = new[]{
            $"/tasks?productid={d.ProductAId}",
            $"/tasks?productId={d.ProductAId}#task",
            $"/crm/products/{d.ProductBId}?productId={d.ProductAId}",
            $"/tasks?productId={d.ProductAId}&productId={d.ProductBId}"};
        try
        {
            foreach (var url in urls)
                await c.ExecuteAsync("""
                    INSERT Messages(User_ID,Title,Content,Category,Icon,Action_URL,Created_Date)
                    VALUES(@user,@title,'synthetic','notification','users',@url,SYSUTCDATETIME())
                    """, new { user = d.MemberAUserId, title, url });
            var inbox = new MessageRepository(host.Configuration);
            Assert.Equal(2, (await inbox.GetUserMessagesAsync(d.MemberAUserId, false, 100)).Count(m => m.title == title));
            await c.ExecuteAsync(
                "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.MemberAUserId });
            Assert.DoesNotContain(await inbox.GetUserMessagesAsync(d.MemberAUserId, false, 100), m => m.title == title);
            Assert.Equal(4, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE Title=@title", new { title }));
        }
        finally
        {
            await c.ExecuteAsync("DELETE Messages WHERE Title=@title", new { title });
        }
    }

    [Fact]
    public async Task Actual_outbox_claim_and_decode_cannot_persist_or_push_after_recipient_revocation()
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        await using var c = await sql.OpenConnectionAsync();
        var account = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM Products WHERE ID=@id", new { id = d.ProductAId });
        var title = "recipient-outbox-" + Guid.NewGuid().ToString("N");
        var scope = new NotificationOutboxScope(
            account,
            d.ProductAId,
            "chat-mention",
            d.MessageAId,
            "recipient:" + Guid.NewGuid().ToString("N"));
        var message = new CreateNotificationMessage
        {
            UserIds = [d.MemberAUserId],
            Title = title,
            Content = "synthetic mention",
            Category = "mention",
            Icon = "mention",
            ActionUrl = $"/crm/chat?groupId={d.GroupAId}&messageId={d.MessageAId}&productId={d.ProductAId}",
            ActorUserId = d.MemberAUserId,
            ConversationId = d.GroupAId,
            ChatMessageId = d.MessageAId
        };
        var eventId = NotificationOutboxContract.EventId(scope);
        try
        {
            await c.ExecuteAsync(
                "INSERT ChatMessageMentions(MessageId,UserId) VALUES(@message,@user)",
                new { message = d.MessageAId, user = d.MemberAUserId });
            await using (var tx = (SqlTransaction)await c.BeginTransactionAsync())
            {
                await NotificationOutboxStore.AppendAsync(c, tx, scope, message);
                await tx.CommitAsync();
            }
            await c.ExecuteAsync(
                "UPDATE NotificationOutboxV1 SET AvailableAt=CONVERT(datetime2,'0001-01-01') WHERE EventId=@eventId",
                new { eventId });
            var store = new NotificationOutboxStore(host.Configuration);
            var lease = Assert.Single(await store.ClaimAsync(1, default));
            Assert.Equal(eventId, lease.EventId);
            var decoded = NotificationOutboxContract.Decode(lease);
            // Revoke after a real durable intent/claim, before its actual Direct delivery boundary.
            await c.ExecuteAsync(
                "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.MemberAUserId });
            var hub = new InboxHub();
            var service = new NotificationDeliveryService(
                host.Configuration,
                new GeneralHubRealtimeNotifier(hub),
                NullLogger<NotificationDeliveryService>.Instance);
            await new DirectNotificationDispatcher(service, NullLogger<DirectNotificationDispatcher>.Instance).DispatchAsync(decoded);
            Assert.Equal(0, hub.Pushes);
            Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE Title=@title", new { title }));
            Assert.True(await store.CompleteAsync(lease, default));
        }
        finally
        {
            await c.ExecuteAsync("""
                DELETE Messages
                WHERE Title=@title;
                DELETE NotificationOutboxV1
                WHERE EventId=@eventId;
                DELETE ChatMessageMentions
                WHERE MessageId=@message AND UserId=@user
                """, new { title, eventId, message = d.MessageAId, user = d.MemberAUserId });
        }
    }
}
