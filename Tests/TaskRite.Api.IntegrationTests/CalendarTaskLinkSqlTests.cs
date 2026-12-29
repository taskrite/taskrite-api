using Dapper;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Calendar;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class CalendarTaskLinkSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    [Trait("Category", "Sql")]
    public async Task Other_role_cannot_read_task_data_through_calendar_and_cross_product_links_are_redacted()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var repository = new CalendarRepository(fixture.Configuration);
        var events = new List<int>();
        var insertedRole = false;
        try
        {
            var role = ProductRoles.All.Single(r => r.Id == ProductRoles.OtherId);
            if (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ProductRoles WHERE Id=@Id", role) == 0)
            {
                await c.ExecuteAsync("""
                    INSERT dbo.ProductRoles(Id,[Key],Name,Description,CanManageMembers,CanAccessDeliveryControl,CanAccessBilling,
                        SortOrder,IsActive)
                    VALUES(@Id,@Key,@Name,@Description,@CanManageMembers,@CanAccessDeliveryControl,@CanAccessBilling,150,1)
                    """, role);
                insertedRole = true;
            }
            // Require the real catalog role; do not create an invented read-only role.
            Assert.Equal(
                "other",
                await c.ExecuteScalarAsync<string>(
                    "SELECT [Key] FROM dbo.ProductRoles WHERE Id=@id AND IsActive=1",
                    new { id = ProductRoles.OtherId }));
            var now = DateTime.UtcNow.AddHours(3);
            await c.ExecuteAsync("UPDATE dbo.Tasks SET DueDate=@now WHERE Id=@id", new { now, id = data.ExistingTaskId });
            events.Add(await repository.CreateEventAsync(
                new()
                {
                    ProductId = data.ProductAId,
                    Title = "Visible meeting",
                    StartDateTime = now,
                    EndDateTime = now.AddHours(1),
                    Visibility = "Company",
                    RelatedTaskId = data.ExistingTaskId,
                    ParticipantUserIds = [data.UserBId]
                },
                data.UserAId));
            var filter = new CalendarFilterDto
            {
                ProductId = data.ProductAId,
                IncludeAssignedTasks = false,
                StartDate = now.Date.AddDays(-1),
                EndDate = now.Date.AddDays(1)
            };
            Assert.Contains(await repository.GetTasksAsync(filter, data.UserBId), t => t.Id == data.ExistingTaskId);
            await c.ExecuteAsync(
                "UPDATE dbo.Product_Users SET RoleId=@role WHERE Product_ID=@product AND User_ID=@user",
                new { role = ProductRoles.OtherId, product = data.ProductAId, user = data.UserBId });
            Assert.True(await ProductMembershipAccess.HasAccessAsync(c, data.ProductAId, data.UserBId));
            Assert.False(await TaskAccessPolicy.HasProductAccessAsync(c, data.ProductAId, data.UserBId));
            Assert.Empty(await repository.GetTasksAsync(filter, data.UserBId));
            Assert.DoesNotContain(await repository.GetAgendaAsync(filter, data.UserBId), i => i.Source == "task");
            var meeting = Assert.Single((await repository.GetEventsAsync(filter, data.UserBId)).Where(e => e.Id == events[0]));
            Assert.Equal("Visible meeting", meeting.Title);
            Assert.Null(meeting.RelatedTaskId);
            Assert.Null(meeting.RelatedTaskTitle);
            Assert.False(meeting.IsTaskBacked);
            var detail = await repository.GetEventDetailAsync(events[0], data.UserBId);
            Assert.NotNull(detail);
            Assert.Null(detail.RelatedTaskId);
            Assert.Null(detail.RelatedTaskTitle);
            var invitation = Assert.Single((await repository.GetInvitationsAsync(data.ProductAId, data.UserBId)).Where(e =>
                e.EventId == events[0]));
            Assert.Null(invitation.RelatedTaskId);
            Assert.Null(invitation.RelatedTaskTitle);
            Assert.Contains(await repository.GetTasksAsync(filter, data.UserAId), t => t.Id == data.ExistingTaskId);
            events.Add(await repository.CreateEventAsync(
                new()
                {
                    ProductId = data.ProductBId,
                    Title = "Legacy link fixture",
                    StartDateTime = now,
                    EndDateTime = now.AddHours(1),
                    Visibility = "Private"
                },
                data.OutsiderUserId));
            // Model an already inconsistent legacy link. Public writes already
            // validate relations; read joins must still fail closed independently.
            await c.ExecuteAsync(
                "UPDATE dbo.CalendarEvents SET RelatedTaskId=@task WHERE Id=@id",
                new { task = data.ExistingTaskId, id = events[1] });
            var legacy = await repository.GetEventDetailAsync(events[1], data.OutsiderUserId);
            Assert.NotNull(legacy);
            Assert.Null(legacy.RelatedTaskId);
            Assert.Null(legacy.RelatedTaskTitle);
            Assert.False(legacy.IsTaskBacked);
            Assert.Equal(2, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CalendarEvents WHERE Id IN @events", new { events }));
        }
        finally
        {
            if (insertedRole)
            {
                await c.ExecuteAsync("""
                    UPDATE dbo.Product_Users
                    SET RoleId=5
                    WHERE Product_ID=@product AND User_ID=@user;
                    DELETE dbo.ProductRoles
                    WHERE Id=@role
                    """, new { product = data.ProductAId, user = data.UserBId, role = ProductRoles.OtherId });
            }
            if (events.Count > 0)
                await c.ExecuteAsync("""
                    DELETE dbo.CalendarEventReminders
                    WHERE CalendarEventId IN @events;
                    DELETE dbo.CalendarEventNotes
                    WHERE CalendarEventId IN @events;
                    DELETE dbo.CalendarEventParticipants
                    WHERE CalendarEventId IN @events;
                    DELETE dbo.CalendarEvents
                    WHERE Id IN @events
                    """, new { events });
        }
    }
}
