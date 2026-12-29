using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Dashboard.Models;
using TaskRite.Api.Infrastructure.Dashboard;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class DashboardTests(TestDatabase test)
{
    private static readonly DateTime Today = TurkeyTime.Now.Date;
    private readonly DashboardRepository _dashboard = new(test.Configuration);

    [Fact]
    public async Task Owner_figures_match_hand_computed_values()
    {
        var team = await TeamAsync();
        var stats = await StatsAsync(team, team.Product.OwnerUserId, "last30");

        // Created in the last 30 days: overdue, today, done and first day.
        Assert.Equal((4, 1, 1, 2), (stats.WeeklyTotalTasks, stats.WeeklyCompletedTasks, stats.WeeklyInProgressTasks, stats.WeeklyPendingTasks));
        Assert.Equal((5, 2, 25, 25m), (stats.MyOpenTaskCount, stats.OpenIssues, stats.CompletionRate, stats.TaskCompletionRate));
        Assert.Equal([("done", 1), ("inprogress", 1), ("todo", 2)], stats.TaskStatusData.OrderBy(item => item.Name).Select(item => (item.Name, item.Value)));
        Assert.Equal([("inprogress", 1), ("todo", 4)], stats.MyWorkStatusData.OrderBy(item => item.Name).Select(item => (item.Name, item.Value)));
        Assert.Equal(30, stats.WeeklyProgressData.Count);
        Assert.Equal([(-29, 1, 0), (-8, 0, 1), (-2, 1, 0), (-1, 1, 1), (0, 1, 0)], stats.WeeklyProgressData
            .Where(day => day.Created + day.Completed > 0).Select(day => ((day.Date - Today).Days, day.Created, day.Completed)));

        // Within one priority a task without a due date comes first.
        Assert.Equal(["first day", "overdue", "undated", "today", "upcoming"], stats.OpenTasks.Select(item => item.Title));
        Assert.Equal(("", Today.AddDays(-3).ToString("yyyy-MM-dd'T'09:30:05"), $"TASK-{team.Overdue}", "todo", "Ada Lovelace"),
            (stats.OpenTasks[0].DueDate, stats.OpenTasks[1].DueDate, stats.OpenTasks[1].Id, stats.OpenTasks[1].Column, stats.OpenTasks[1].Assignee));
        Assert.Equal(
            (1, 1, 2, 2),
            (stats.AttentionSummary.OverdueTasks, stats.AttentionSummary.DueTodayTasks, stats.AttentionSummary.HighPriorityTasks, stats.AttentionSummary.UnassignedTickets));

        Assert.Equal((2, 1), (stats.OpenSupportTickets, stats.CriticalTickets));
        Assert.Equal(["waiting", "old"], stats.SupportTickets.Select(item => item.Title));
        Assert.Equal((Today.AddDays(-1).ToString("yyyy-MM-dd'T'00:00:00"), "Support"), (stats.SupportTickets[0].CreatedDate, stats.SupportTickets[0].CustomerName));
        Assert.Equal((team.Support, "Support", 2), Assert.Single(stats.DepartmentBreakdown.Select(item => (item.DepartmentId, item.Name, item.OpenRequests))));

        // Two of three tickets kept their limit; one of them by exactly nothing to spare.
        Assert.Equal((3, 66.6667m), (stats.SLAObservationCount, Math.Round(stats.SLAComplianceRate, 4)));
        // (30 + 15) / 2 and (60 + 61 + 21) / 3 minutes.
        Assert.Equal((2, 22.5m), (stats.FirstResponseObservationCount, stats.AverageFirstResponseMinutes));
        Assert.Equal(47.33m, stats.TeamWeekly!.AverageResolutionMinutes);

        Assert.Equal(3.10m, stats.TotalHours);
        Assert.Equal([(3, 1, 3.75m), (1, 0, 0m)], stats.TeamPerformanceData.Select(item => (item.Tasks, item.Completed, item.Hours!.Value)));
        Assert.Equal([(team.Lead, 1, 2), (team.Product.OwnerUserId, 0, 1), (team.Developer, 1, 0)],
            stats.TeamWeekly.Members.Select(item => (item.UserId!.Value, item.CompletedTasks, item.ResolvedTickets)));
        Assert.Equal(WeekCounts(-1, -8), stats.TeamWeekly.Weeks.Select(week => week.CompletedTasks));
        Assert.Equal(WeekCounts(-2, -2, -5), stats.TeamWeekly.Weeks.Select(week => week.ResolvedTickets));

        var sprint = Assert.Single(stats.ActiveSprints);
        Assert.Equal((5, 2, 1, Today.AddDays(-5)), (sprint.RemainingDays, sprint.TotalTasks, sprint.CompletedTasks, sprint.StartDate));
        Assert.True(stats.SprintDataAvailable);
        Assert.Equal("Europe/Istanbul", stats.DataTimeZone);
    }

    [Fact]
    public async Task Period_moves_its_figures_and_leaves_snapshots_alone()
    {
        var team = await TeamAsync();
        var week = await StatsAsync(team, team.Product.OwnerUserId, "last7");
        Assert.Equal((3, 1, 33, 5, 7), (week.TotalTasks, week.CompletedTasks, week.CompletionRate, week.MyOpenTaskCount, week.WeeklyProgressData.Count));

        // A period that has no tickets has no average rather than an average of zero.
        await test.Data.ExecuteAsync(
            "UPDATE dbo.Support_Tickets SET Created_At = @old, Completed_At = NULL WHERE Product_ID = @Id",
            new { old = Today.AddDays(-90), team.Product.Id });
        await test.Data.ExecuteAsync("UPDATE dbo.TaskSprints SET EndDate = @end WHERE ProductId = @Id", new { end = Today.AddDays(-1), team.Product.Id });
        var empty = await StatsAsync(team, team.Product.OwnerUserId, "last7");
        Assert.Equal(
            (0, 0m, 0, null, null),
            (
                empty.SLAObservationCount,
                empty.SLAComplianceRate,
                empty.FirstResponseObservationCount,
                empty.AverageFirstResponseMinutes,
                empty.TeamWeekly!.AverageResolutionMinutes));
        Assert.Equal(0, Assert.Single(empty.ActiveSprints).RemainingDays);
        foreach (var period in new[] { "week", "lastweek" })
            Assert.Equal(5, (await StatsAsync(team, team.Product.OwnerUserId, period)).MyOpenTaskCount);
    }

    [Fact]
    public async Task Everyone_sees_only_what_their_role_allows()
    {
        var team = await TeamAsync();

        var owner = await StatsAsync(team, team.Product.OwnerUserId, "last30");
        Assert.Equal(("product", 3), (owner.ActivityScope, owner.RecentActivities.Count));
        Assert.Equal(["by developer", "by lead", "by owner"], owner.RecentActivities.Select(item => item.Value));
        var newest = owner.RecentActivities[0];
        Assert.Equal((Today.AddHours(-3), $"{team.Overdue}", "task", false), (newest.OccurredAt, newest.SourceId, newest.Type, newest.IsSelf));

        var developer = await StatsAsync(team, team.Developer, "last30");
        Assert.Equal(("self", "by developer"), (developer.ActivityScope, Assert.Single(developer.RecentActivities).Value));
        Assert.Null(developer.TeamWeekly);
        Assert.Empty(developer.TeamPerformanceData);
        Assert.Equal((0, 3.75m), (developer.OpenSupportTickets, developer.TotalHours));
        var work = developer.PersonalWork!;
        Assert.Equal((3, 1, 1, 1, 1, 1), (work.Open, work.Overdue, work.DueToday, work.Upcoming, work.HighPriority, work.CompletedInPeriod));
        Assert.Equal(["overdue", "today", "upcoming"], developer.MyTasks.Select(item => item.Title));

        var lead = await StatsAsync(team, team.Lead, "last30");
        Assert.Equal("department", lead.ActivityScope);
        Assert.Equal(["by lead", "by owner"], lead.RecentActivities.Select(item => item.Value));
        Assert.Equal(WeekCounts(-8), lead.TeamWeekly!.Weeks.Select(week => week.CompletedTasks));
        Assert.Equal(
            [(team.Lead, 1, 2), (team.Product.OwnerUserId, 0, 1)],
            lead.TeamWeekly.Members.Select(item => (item.UserId!.Value, item.CompletedTasks, item.ResolvedTickets)));
        Assert.Empty(lead.TeamPerformanceData);

        var department = await StatsAsync(team, team.Product.OwnerUserId, "last30", team.Support);
        Assert.Equal(("department", 0, 2), (department.ActivityScope, department.TotalTasks, department.OpenSupportTickets));
        // The only visible task is the lead's, so the activity on the developer's task is out of scope.
        Assert.Equal(["by lead"], department.RecentActivities.Select(item => item.Value));
        Assert.Empty(department.ActiveSprints);
    }

    [Fact]
    public async Task Access_names_position_and_departments()
    {
        var team = await TeamAsync();
        var category = await test.Data.InsertAsync("""
            INSERT INTO dbo.Department_Categories (Product_ID, Code, Name, Dashboard_Template_Key)
            VALUES (@Id, 'HELP', 'Help', 'help')
            """, new { team.Product.Id }, "ID");
        await test.Data.ExecuteAsync("UPDATE dbo.Departments SET Category_ID = @category WHERE ID = @Support", new { category, team.Support });

        var lead = await _dashboard.GetAccessSnapshotAsync(team.Product.Id, team.Lead);
        Assert.Equal((true, true, false, true), (lead.ProductAccessible, lead.TaskRead, lead.TeamRead, lead.ClockworkRead));
        Assert.Equal([team.Support], lead.ManagedDepartmentIds);
        var department = Assert.Single(lead.Departments);
        Assert.Equal(
            (team.Support, "Support", "HELP", "Help", "help", true),
            (department.Id, department.Name, department.CategoryCode, department.CategoryName, department.DashboardTemplateKey, department.IsPrimary));
        Assert.Equal(await test.Data.ScalarAsync<string>("SELECT \"key\" FROM dbo.ProductRoles WHERE Id = 5"), lead.Position);

        var owner = await _dashboard.GetAccessSnapshotAsync(team.Product.Id, team.Product.OwnerUserId);
        Assert.True(owner.TeamRead);
        Assert.Empty(owner.ManagedDepartmentIds);
        Assert.False((await _dashboard.GetAccessSnapshotAsync(team.Product.Id, await test.Data.UserAsync())).ProductAccessible);
        Assert.Equal("GENERAL", Assert.Single((await _dashboard.GetAccessSnapshotAsync(team.Product.Id, team.Developer)).Departments).CategoryCode);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => StatsAsync(team, team.Developer, "week", team.Support));
    }

    [Fact]
    public async Task Layout_is_saved_once_per_version()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        Assert.Null(await _dashboard.GetUserLayoutAsync(product.Id, user, "IT"));

        async Task<bool> SaveAsync(int version, int height)
        {
            var layout = new DashboardLayoutDto { Version = version, RowHeight = height };
            try
            {
                await _dashboard.SaveUserLayoutAsync(product.Id, user, "IT", layout);
                Assert.Equal(version + 1, layout.Version);
                return true;
            }
            catch (DashboardLayoutConflictException)
            {
                Assert.Equal(version, layout.Version);
                return false;
            }
        }

        for (var version = 0; version < 3; version++)
        {
            var saved = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => SaveAsync(version, 100 + index)));
            var winner = Assert.Single(Enumerable.Range(0, 8), index => saved[index]);
            var stored = (await _dashboard.GetUserLayoutAsync(product.Id, user, "it"))!;
            Assert.Equal((version + 1, 100 + winner, false), (stored.Version, stored.RowHeight, stored.IsInherited));
        }
        Assert.False(await SaveAsync(9, 1));

        var inherited = (await _dashboard.GetUserLayoutAsync(product.Id, user, "FINANCE"))!;
        Assert.Equal((0, true), (inherited.Version, inherited.IsInherited));
    }

    private sealed record Team(TestProduct Product, int Developer, int Lead, int Support, int Overdue);

    /// <summary>
    /// The owner and the lead work in Support, which the lead manages; the developer works in Sales. All times are
    /// Turkish wall time relative to today.
    /// </summary>
    private async Task<Team> TeamAsync()
    {
        var product = await test.Data.ProductAsync();
        var (id, owner) = (product.Id, product.OwnerUserId);
        var developer = await test.Data.NewMemberAsync(id);
        var lead = await test.Data.NewMemberAsync(id);
        var support = await DepartmentAsync(id, "Support", (owner, "member"), (lead, " Manager"));
        await DepartmentAsync(id, "Sales", (developer, "member"));
        var inProgress = await test.Data.ColumnAsync(id, "inprogress", 5);

        async Task<int> AddTaskAsync(string title, string priority, int column, double created, DateTime? due = null, int? assignee = null, DateTime? completed = null)
        {
            var task = await test.Data.TaskAsync(product, title);
            await test.Data.ExecuteAsync("""
                UPDATE dbo.Tasks
                SET Priority = @priority, ProductColumnId = @column, CreatedAt = @createdAt, DueDate = @due, AssigneeId = @assignee, CompletionAt = @completed
                WHERE Id = @task
                """, new { priority, column, createdAt = Today.AddDays(created), due, assignee, completed, task });
            return task;
        }

        var (todo, done) = (product.TodoColumnId, product.DoneColumnId);
        var overdue = await AddTaskAsync("overdue", "high", todo, -0.5, Today.AddDays(-3).Add(new(9, 30, 5)), developer);
        var today = await AddTaskAsync("today", "low", inProgress, 0, Today.AddHours(12), developer);
        var finished = await AddTaskAsync("done", "critical", done, -2, null, developer, Today.AddMinutes(-1));
        await AddTaskAsync("old done", "low", done, -40, null, lead, Today.AddDays(-8));
        await AddTaskAsync("first day", "critical", todo, -29);
        await AddTaskAsync("upcoming", "low", todo, -29.25, Today.AddDays(7).AddHours(23), developer);
        await AddTaskAsync("undated", "low", todo, -50);
        await test.Data.ExecuteAsync("UPDATE dbo.Tasks SET IsDeleted = 1 WHERE Id = @removed", new { removed = await AddTaskAsync("removed", "high", todo, -1) });

        async Task<int> AddTicketAsync(string title, string? status, string priority, DateTime created, DateTime? completed = null, int? assignee = null)
            => await test.Data.InsertAsync("""
                INSERT INTO dbo.Support_Tickets (Product_ID, Title, Status, Priority, To_Department, Created_By, Assigned_To, Created_At, Completed_At, Is_Deleted)
                VALUES (@id, @title, @status, @priority, @support, @developer, @assignee, @created, @completed, 0)
                """, new { id, title, status, priority, support, developer, assignee, created, completed }, "ID");
        async Task AddReplyAsync(int ticket, int user, DateTime at)
            => await test.Data.ExecuteAsync("""
                INSERT INTO dbo.Support_Ticket_Responses (Ticket_ID, Content, Created_By, Created_At)
                VALUES (@ticket, 'x', @user, @at)
                """, new { ticket, user, at });

        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.SupportTicketSlaPolicies (ProductId, Priority, FirstResponseMinutes, ResolutionMinutes)
            VALUES (@id, 'High', 10, 60), (@id, 'critical', 10, 30)
            """, new { id });
        var waitingSince = Today.AddDays(-1);
        var waiting = await AddTicketAsync("waiting", "open", "critical", waitingSince);
        await AddReplyAsync(waiting, developer, waitingSince.AddMinutes(10));
        await AddReplyAsync(waiting, lead, waitingSince.AddMinutes(30));
        await AddTicketAsync("old", null, "low", Today.AddDays(-60));
        // Sixty minute boundaries, though less than sixty minutes passed.
        var morning = Today.AddDays(-2).AddHours(9);
        var inTime = await AddTicketAsync("in time", "Resolved", "high", morning.AddSeconds(50), morning.AddMinutes(60).AddSeconds(10), lead);
        await AddReplyAsync(inTime, lead, morning.AddMinutes(45));
        await AddReplyAsync(inTime, lead, morning.AddMinutes(15).AddSeconds(55));
        await AddTicketAsync("late", "closed", "high", morning, morning.AddMinutes(61), lead);
        await AddTicketAsync("quick", "resolved", "critical", Today.AddDays(-5), Today.AddDays(-5).AddMinutes(21), owner);

        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.TimeEntries (ProductId, Hours, Date, DeveloperId, CreatedBy)
            VALUES (@id, 1.25, @yesterday, @developer, @developer), (@id, 2.5, @Today, @developer, @developer), (@id, 3.1, @Today, @owner, @owner),
                (@id, 9, @before, @owner, @owner)
            """, new { id, yesterday = Today.AddDays(-1), Today, before = Today.AddDays(-30), developer, owner });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Task_History (Task_ID, Action_Type, Field_Changed, New_Value, Actor_User_ID, Created_At)
            VALUES (@overdue, 'updated', 'Status', 'by developer', @developer, @Today), (@overdue, 'updated', 'Status', 'by owner', @owner, @third),
                (@overdue, 'updated', 'Status', 'too old', @owner, @before)
            """, new { overdue, developer, owner, Today, third = Today.AddHours(-2), before = Today.AddDays(-30) });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Support_Ticket_History (Ticket_ID, Action_Type, New_Value, Actor_User_ID, Created_At)
            VALUES (@waiting, 'reply', 'by lead', @lead, @at)
            """, new { waiting, lead, at = Today.AddHours(-1) });

        var sprint = await test.Data.InsertAsync("""
            INSERT INTO dbo.TaskSprints (ProductId, Name, Status, StartDate, EndDate)
            VALUES (@id, 'Sprint', 'active', @start, @end)
            """, new { id, start = Today.AddDays(-5), end = Today.AddDays(5).AddHours(23) });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.TaskSprintAssignments (TaskId, SprintId, IsDeleted)
            VALUES (@overdue, @sprint, 0), (@finished, @sprint, 0), (@today, @sprint, 1)
            """, new { overdue, finished, today, sprint });
        return new(product, developer, lead, support, overdue);
    }

    private async Task<int> DepartmentAsync(int productId, string name, params (int User, string Role)[] members)
    {
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@productId, @name)", new { productId, name }, "ID");
        foreach (var (user, role) in members)
            await test.Data.ExecuteAsync("""
                INSERT INTO dbo.Department_Users (Department_ID, User_ID, Role, Is_Primary)
                VALUES (@department, @user, @role, 1)
                """, new { department, user, role });
        return department;
    }

    private async Task<DashboardStatsDto> StatsAsync(Team team, int userId, string period, int? departmentId = null)
        => await _dashboard.GetScopedStatsAsync(
            team.Product.Id,
            userId,
            new() { Period = period, DepartmentId = departmentId },
            await _dashboard.GetAccessSnapshotAsync(team.Product.Id, userId));

    /// <summary>How many of these days, counted from today, fall into each of the last six weeks starting on Monday.</summary>
    private static int[] WeekCounts(params int[] days)
    {
        var monday = Today.AddDays(-(((int)Today.DayOfWeek + 6) % 7));
        return [.. Enumerable.Range(0, 6).Select(week => days.Count(day =>
            Today.AddDays(day) >= monday.AddDays(7 * (week - 5)) && Today.AddDays(day) < monday.AddDays(7 * (week - 4))))];
    }
}
