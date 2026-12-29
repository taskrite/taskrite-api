using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Calendar;
using TaskRite.Api.Infrastructure.Dashboard;
using TaskRite.Api.Infrastructure.UserProfiles;
using static TaskRite.Api.DatabaseTests.TaskServices;

namespace TaskRite.Api.DatabaseTests;

/// <summary>
/// An installation far away from the UTC+03:00 clock of the stored values. Whatever the time is now, one of the two
/// zones is on another calendar day than Turkey.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class InstallationTimeZoneTests(TestDatabase test)
{
    private const string East = "Pacific/Kiritimati";
    private const string West = "Pacific/Pago_Pago";

    private IConfiguration In(string timeZone) => test.ConfigurationWith((InstallationTimeZone.Setting, timeZone));

    [Theory]
    [InlineData(East)]
    [InlineData(West)]
    public async Task Dashboard_days_begin_at_local_midnight(string timeZone)
    {
        var zone = InstallationTimeZone.Find(timeZone)!;
        var today = zone.Now.Date;
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        async Task AddAsync(string title, DateTime created, DateTime? due = null, DateTime? completed = null)
        {
            var task = await test.Data.TaskAsync(product, title, user);
            await test.Data.ExecuteAsync("""
                UPDATE dbo.Tasks
                SET CreatedAt = @created, DueDate = @due, CompletionAt = @completed, ProductColumnId = @column, AssigneeId = @user
                WHERE Id = @task
                """,
                new
                {
                    created = zone.ToStored(created),
                    due,
                    completed = completed is { } at ? zone.ToStored(at) : (DateTime?)null,
                    column = completed is null ? product.TodoColumnId : product.DoneColumnId,
                    user,
                    task
                });
        }
        await AddAsync("just after midnight", today, today);
        await AddAsync("just before midnight", today.AddSeconds(-1), today.AddDays(-1));
        await AddAsync("finished late", today.AddDays(-3).AddHours(1), completed: today.AddDays(-2).AddHours(23.5));

        var dashboard = new DashboardRepository(In(timeZone));
        var stats = await dashboard.GetScopedStatsAsync(product.Id, user, new() { Period = "last7" }, await dashboard.GetAccessSnapshotAsync(product.Id, user));

        Assert.Equal(timeZone, stats.DataTimeZone);
        Assert.Equal((today.AddDays(-6).ToString("yyyy-MM-dd"), today.ToString("yyyy-MM-dd")), (stats.RangeStart, stats.RangeEnd));
        Assert.Equal([(-3, 1, 0), (-2, 0, 1), (-1, 1, 0), (0, 1, 0)], stats.WeeklyProgressData
            .Where(day => day.Created + day.Completed > 0).Select(day => ((day.Date - today).Days, day.Created, day.Completed)));
        Assert.Equal((1, 1), (stats.AttentionSummary.DueTodayTasks, stats.AttentionSummary.OverdueTasks));
        Assert.Equal(1, stats.TeamWeekly!.Weeks.Sum(week => week.CompletedTasks));
    }

    [Theory]
    [InlineData(East)]
    [InlineData(West)]
    public async Task Sprint_points_belong_to_the_local_day(string timeZone)
    {
        var today = InstallationTimeZone.Find(timeZone)!.Now.Date;
        var tasks = new TaskServices(In(timeZone));
        var product = await test.Data.ProductAsync();
        var sprint = Ok(await tasks.Sprints.CreateSprintAsync(
            new() { ProductId = product.Id, Name = "Sprint", StartDate = today, EndDate = today.AddDays(13) },
            product.OwnerUserId)).Id;
        Ok(await tasks.Sprints.ActivateSprintAsync(sprint, product.OwnerUserId));
        await tasks.CreateTaskAsync(product, "added", request =>
        {
            request.SprintIds = [sprint];
            request.StoryPoints = 2;
        });
        await tasks.Analytics.CaptureActiveAsync(default);

        var analytics = Ok(await tasks.Analytics.GetAnalyticsAsync(sprint, product.OwnerUserId));
        var day = Assert.Single(analytics.Daily);
        Assert.Equal((today, 2L, 1), (day.SnapshotDate, day.AddedStoryPoints, day.AddedTasks));
        Assert.Equal((timeZone, true, 0), (analytics.CalendarTimeZone, analytics.CommitmentValid, analytics.MissingDays));
    }

    [Theory]
    [InlineData(East, 14)]
    [InlineData(West, -11)]
    public async Task Calendar_reminds_at_the_right_moment_and_filters_by_the_viewers_days(string timeZone, int offset)
    {
        var zone = InstallationTimeZone.Find(timeZone)!;
        var calendar = new CalendarRepository(In(timeZone));
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var day = zone.Now.Date.AddDays(10);
        async Task<int> CreateAsync(DateTime start, bool allDay) => await calendar.CreateEventAsync(new()
        {
            ProductId = product.Id,
            Title = "Meeting",
            Visibility = "Company",
            ReminderMinutes = 30,
            AllDay = allDay,
            StartDateTime = start,
            EndDateTime = start.AddHours(1)
        }, user);
        Task<DateTime> RemindedAsync(int id) => test.Data.ScalarAsync<DateTime>("""
            SELECT ReminderAtUtc
            FROM dbo.CalendarEventReminderDeliveries
            WHERE CalendarEventId = @id AND DeliveryType = 'Reminder' AND IsDeleted = 0
            """, new { id });

        var early = await CreateAsync(zone.ToStored(day.AddHours(1)), allDay: false);
        var wholeDay = await CreateAsync(day, allDay: true);
        Assert.Equal(day.AddHours(1 - offset).AddMinutes(-30), await RemindedAsync(early));
        Assert.Equal(day.AddHours(-offset).AddMinutes(-30), await RemindedAsync(wholeDay));

        async Task<int[]> FoundAsync(DateTime on, string? viewer = null)
            => [.. (await calendar.GetEventsAsync(new CalendarFilterDto { ProductId = product.Id, StartDate = on, EndDate = on, TimeZone = viewer }, user))
                .Select(item => item.Id)
                .Order()];
        Assert.Equal(new[] { early, wholeDay }.Order(), await FoundAsync(day));
        Assert.Empty(await FoundAsync(day.AddDays(1)));
        // One in the morning here is the day before for someone in Honolulu when this place is east of it.
        var there = InstallationTimeZone.Find("Pacific/Honolulu")!.FromUtc(zone.ToUtc(day.AddHours(1))).Date;
        Assert.Contains(early, await FoundAsync(there, "Pacific/Honolulu"));
    }

    [Theory]
    [InlineData(East)]
    [InlineData(West)]
    public async Task Profile_counts_the_local_month(string timeZone)
    {
        var zone = InstallationTimeZone.Find(timeZone)!;
        var today = zone.Now.Date;
        var month = today.AddDays(1 - today.Day);
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var department = await test.Data.DepartmentAsync(product.Id);
        await test.Data.SupportTicketAsync(product.Id, user, department, user, "resolved", "low", zone.ToStored(month.AddDays(-3)), zone.ToStored(month), "first minute");
        await test.Data.SupportTicketAsync(
            product.Id,
            user,
            department,
            user,
            "resolved",
            "low",
            zone.ToStored(month.AddDays(-3)),
            zone.ToStored(month.AddSeconds(-1)),
            "month before");
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.TimeEntries (ProductId, Hours, Date, DeveloperId, CreatedBy)
            VALUES (@Id, 2, @month, @user, @user), (@Id, 4, @before, @user, @user)
            """,
            new { product.Id, month, before = month.AddDays(-1), user });

        var profile = await new UserProfileRepository(In(timeZone), new TestEnvironment()).GetProfileAsync(product.Id, user);
        Assert.Equal((2d, 1), (profile.HoursLogged, profile.ResolvedTickets));
    }
}
