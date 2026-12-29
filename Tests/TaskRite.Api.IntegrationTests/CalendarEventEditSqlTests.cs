using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Calendar;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>What editing an event does to its invitations, its reminders and its place in the calendar.</summary>
public sealed class CalendarEventEditSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    private static readonly DateTime Start = TurkeyTime.Now.Date.AddDays(10).AddHours(14);

    [Fact]
    public async Task Editing_keeps_answers_and_asks_only_newly_invited_users()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var calendar = new CalendarRepository(fixture.Configuration);
        try
        {
            var id = await CreateAsync(calendar, data, data.UserBId);
            Task<Invitation> Invited() => sql.QuerySingleAsync<Invitation>(
                """
                SELECT InvitationStatus, IsDeleted, RespondedAt
                FROM dbo.CalendarEventParticipants
                WHERE CalendarEventId=@id AND UserId=@user
                """,
                new { id, user = data.UserBId });
            Assert.Equal("Pending", (await Invited()).InvitationStatus);

            await calendar.UpdateInvitationStatusAsync(id, data.UserBId, new() { Status = "Accepted" });
            await calendar.UpdateEventAsync(id, Edit(Start.AddHours(1), 30, data.UserBId), data.UserAId);
            var kept = await Invited();
            Assert.Equal("Accepted", kept.InvitationStatus);
            Assert.False(kept.IsDeleted);
            Assert.NotNull(kept.RespondedAt);

            await calendar.UpdateEventAsync(id, Edit(Start, 30), data.UserAId);
            Assert.True((await Invited()).IsDeleted);

            await calendar.UpdateEventAsync(id, Edit(Start, 30, data.UserBId), data.UserAId);
            var again = await Invited();
            Assert.Equal("Pending", again.InvitationStatus);
            Assert.False(again.IsDeleted);
            Assert.Null(again.RespondedAt);
        }
        finally
        {
            await DeleteEventsAsync(sql, data.ProductAId);
        }
    }

    [Theory]
    [InlineData("Sent")]
    [InlineData("Failed")]
    [InlineData("Processing")]
    public async Task A_finished_reminder_is_planned_again_only_when_its_time_changed(string status)
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var calendar = new CalendarRepository(fixture.Configuration);
        try
        {
            var id = await CreateAsync(calendar, data);
            Task<string?> Live(string type) => sql.QuerySingleOrDefaultAsync<string?>(
                """
                SELECT Status
                FROM dbo.CalendarEventReminderDeliveries
                WHERE CalendarEventId=@id AND DeliveryType=@type AND IsDeleted=0
                """,
                new { id, type });
            await sql.ExecuteAsync(
                "UPDATE dbo.CalendarEventReminderDeliveries SET Status=@status WHERE CalendarEventId=@id",
                new { id, status });

            await calendar.UpdateEventAsync(id, Edit(Start, 30), data.UserAId);
            Assert.Equal(status, await Live("Reminder"));
            Assert.Equal(status, await Live("Started"));

            await calendar.UpdateEventAsync(id, Edit(Start, 60), data.UserAId);
            Assert.Equal("Pending", await Live("Reminder"));
            Assert.Equal(status, await Live("Started"));

            await calendar.UpdateEventAsync(id, Edit(Start.AddDays(1), 60), data.UserAId);
            Assert.Equal("Pending", await Live("Reminder"));
            Assert.Equal("Pending", await Live("Started"));
        }
        finally
        {
            await DeleteEventsAsync(sql, data.ProductAId);
        }
    }

    [Fact]
    public async Task The_last_day_of_the_period_counts_in_full_for_events_and_tasks()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var calendar = new CalendarRepository(fixture.Configuration);
        try
        {
            var id = await CreateAsync(calendar, data);
            await sql.ExecuteAsync("UPDATE dbo.Tasks SET DueDate=@Start WHERE Id=@task", new { Start, task = data.ExistingTaskId });
            async Task<(bool Event, bool Task)> Found(DateTime from, DateTime to)
            {
                var filter = new CalendarFilterDto { ProductId = data.ProductAId, StartDate = from, EndDate = to };
                return ((await calendar.GetEventsAsync(filter, data.UserAId)).Any(item => item.Id == id),
                    (await calendar.GetTasksAsync(filter, data.UserAId)).Any(item => item.Id == data.ExistingTaskId));
            }

            Assert.Equal((true, true), await Found(Start.Date, Start.Date));
            Assert.Equal((false, false), await Found(Start.Date.AddDays(-5), Start.Date.AddDays(-1)));
            Assert.Equal((false, false), await Found(Start.Date.AddDays(1), Start.Date.AddDays(5)));
        }
        finally
        {
            await DeleteEventsAsync(sql, data.ProductAId);
        }
    }

    [Fact]
    public async Task The_stored_schedule_is_read_back_unchanged()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var calendar = new CalendarRepository(fixture.Configuration);
        try
        {
            var id = await CreateAsync(calendar, data);

            Assert.Equal(new(Start, 30), await calendar.GetEventScheduleAsync(id));
            Assert.Null(await calendar.GetEventScheduleAsync(-1));
        }
        finally
        {
            await DeleteEventsAsync(sql, data.ProductAId);
        }
    }

    private static Task<int> CreateAsync(CalendarRepository calendar, MobileTaskManagementFixture data, params int[] invited)
        => calendar.CreateEventAsync(new()
        {
            ProductId = data.ProductAId,
            Title = "Synthetic meeting",
            StartDateTime = Start,
            EndDateTime = Start.AddHours(1),
            Visibility = "Company",
            ReminderMinutes = 30,
            ParticipantUserIds = [.. invited]
        }, data.UserAId);

    private static UpdateCalendarEventDto Edit(DateTime start, int reminderMinutes, params int[] invited) => new()
    {
        Title = "Synthetic meeting",
        StartDateTime = start,
        EndDateTime = start.AddHours(1),
        Visibility = "Company",
        ReminderMinutes = reminderMinutes,
        ParticipantUserIds = [.. invited]
    };

    private static Task DeleteEventsAsync(SqlConnection sql, int product) => sql.ExecuteAsync("""
        DECLARE @events TABLE(Id int); INSERT @events SELECT Id FROM dbo.CalendarEvents WHERE ProductId=@product;
        DELETE dbo.CalendarEventReminderDeliveries WHERE CalendarEventId IN (SELECT Id FROM @events);
        DELETE dbo.CalendarEventReminders WHERE CalendarEventId IN (SELECT Id FROM @events);
        DELETE dbo.CalendarEventParticipants WHERE CalendarEventId IN (SELECT Id FROM @events);
        DELETE dbo.CalendarEvents WHERE Id IN (SELECT Id FROM @events);
        """, new { product });

    private sealed record Invitation(string InvitationStatus, bool IsDeleted, DateTime? RespondedAt);
}
