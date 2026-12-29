using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Dashboard.Models;
using TaskRite.Api.Infrastructure.Dashboard;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Requires the existing native sandbox + disposable SQL fixture. No production fallback.
public sealed class DepartmentDashboardScopeIntegrationTests(SqlServerIntegrationFixture fixture)
    : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task AuthorizedCohortsInboxUnionRevocationAndLayoutConflicts()
    {
        var database = "TaskRite_Dashboard_" + Guid.NewGuid().ToString("N") + "_Integration_Test";
        var builder = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" };
        await using var master = new SqlConnection(builder.ConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"CREATE DATABASE [{database}]");
        try
        {
            builder.InitialCatalog = database;
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = builder.ConnectionString,
                    // The rows below are dated with GETDATE(), and the clock of the test server is in this zone.
                    ["Installation:TimeZone"] = "Europe/Istanbul"
                })
                .Build();
            var repository = new DashboardRepository(config);
            await using var sql = new SqlConnection(builder.ConnectionString);
            await sql.OpenAsync();
            await sql.ExecuteAsync(@"
              CREATE TABLE dbo.Products(ID int PRIMARY KEY,Owner_User_ID int,Manager_User_ID int);
              CREATE TABLE dbo.ProductRoles(Id int PRIMARY KEY,[Key] nvarchar(100),IsActive bit);
              CREATE TABLE dbo.Product_Users(ID int IDENTITY PRIMARY KEY,Product_ID int,User_ID int,RoleId int,Role nvarchar(100),
                  IS_DELETED bit,Status int);
              CREATE TABLE dbo.Department_Categories(ID int PRIMARY KEY,Code nvarchar(100),Name nvarchar(100),
                  Dashboard_Template_Key nvarchar(100),Is_Active bit,Product_ID int,Is_System bit,Created_By int);
              CREATE TABLE dbo.Departments(ID int PRIMARY KEY,Product_ID int,Name nvarchar(100),Category_ID int,Is_Deleted bit);
              CREATE TABLE dbo.Department_Users(ID int IDENTITY PRIMARY KEY,User_ID int,Department_ID int,Is_Deleted bit,
                  Is_Primary bit,Role nvarchar(50));
              CREATE TABLE dbo.Principals(ID int PRIMARY KEY,Principal_Type nvarchar(20),User_ID int,Display_Name nvarchar(100));
              CREATE TABLE dbo.User_Profiles(User_ID int PRIMARY KEY,Name nvarchar(100),Surname nvarchar(100));
              CREATE TABLE dbo.ProductColumns(Id int PRIMARY KEY,ProductId int,ColumnName nvarchar(100),ColumnLabel nvarchar(100),
                  Status nvarchar(30));
              CREATE TABLE dbo.Tasks(Id int PRIMARY KEY,ProductId int,Title nvarchar(100),Priority nvarchar(30),CreatedAt datetime2,
                  UpdatedAt datetime2,CompletionAt datetime2,DueDate datetime2,Status nvarchar(30),ProductColumnId int,
                  AssigneePrincipalId int,AssigneeId int,IsDeleted bit);
              CREATE TABLE dbo.Support_Tickets(ID int PRIMARY KEY,Product_ID int,Title nvarchar(100),Status nvarchar(30),
                  Priority nvarchar(30),Assigned_To int,Created_At datetime2,Updated_At datetime2,Completed_At datetime2,
                  To_Department int,From_Department int,Created_By int,Is_Deleted bit);
              CREATE TABLE dbo.TimeEntries(ProductId int,DeveloperId int,Hours decimal(9,2),[Date] datetime2,IsDeleted bit);
              CREATE TABLE dbo.Task_History(ID int IDENTITY PRIMARY KEY,Task_ID int,Action_Type nvarchar(60),
                  Field_Changed nvarchar(60),New_Value nvarchar(200),Actor_User_ID int,Actor_Name nvarchar(100),Created_At datetime2);
              CREATE TABLE dbo.Support_Ticket_History(ID int IDENTITY PRIMARY KEY,Ticket_ID int,Action_Type nvarchar(60),
                  Field_Changed nvarchar(60),New_Value nvarchar(200),Actor_User_ID int,Actor_Name nvarchar(100),Created_At datetime2);
              CREATE TABLE dbo.SupportTicketSlaPolicies(ProductId int,Priority nvarchar(30),ResolutionMinutes int,IsActive bit);
              CREATE TABLE dbo.TaskSprints(Id int PRIMARY KEY,ProductId int,Name nvarchar(100),StartDate datetime2,
                  EndDate datetime2,Status nvarchar(30),IsDeleted bit);
              CREATE TABLE dbo.TaskSprintAssignments(TaskId int,SprintId int,IsDeleted bit);
              CREATE TABLE dbo.Support_Ticket_Responses(ID int IDENTITY PRIMARY KEY,Ticket_ID int,Created_By int,
                  Created_At datetime2,Is_Deleted bit);
              CREATE TABLE dbo.User_Dashboard_Layouts(Product_ID int,User_ID int,Department_Category_Code nvarchar(100),
                  Layout_Json nvarchar(max),Version int,Created_At datetime2,Updated_At datetime2,
                  PRIMARY KEY(Product_ID,User_ID,Department_Category_Code));
              INSERT dbo.Products VALUES(10,4,NULL),(20,9,NULL);
              INSERT dbo.ProductRoles VALUES(1,'software-developer',1),(2,'other',1);
              INSERT dbo.Product_Users(Product_ID,User_ID,RoleId,Role,IS_DELETED,Status)
              VALUES(10,1,1,'developer',0,1),(10,2,2,'other',0,1),(10,3,2,'other',0,1);
              INSERT dbo.Department_Categories VALUES(1,'IT','IT','it',1,NULL,1,NULL),(2,'FINANCE','Finance','finance',1,NULL,1,NULL);
              INSERT dbo.Departments VALUES(11,10,'Renamed Engineering',1,0),(12,10,'Finance',2,0),(21,20,'Foreign',2,0);
              INSERT dbo.Department_Users(User_ID,Department_ID,Is_Deleted,Is_Primary)
              VALUES(1,11,0,1),(2,12,0,1),(3,11,0,1),(3,12,0,0),(4,11,0,1),(4,12,0,0);
              INSERT dbo.Principals VALUES(101,'USER',1,'Engineer'),(102,'USER',2,'Finance');
              INSERT dbo.User_Profiles VALUES(1,'Test','Engineer'),(2,'Test','Finance');
              INSERT dbo.ProductColumns VALUES(1,10,'Todo','Todo','todo'),(2,10,'Done','Done','done');
              INSERT dbo.Tasks
              VALUES(1,10,'Open IT','high',GETDATE(),GETDATE(),NULL,GETDATE(),'todo',1,101,1,0),
                  (2,10,'Open Finance','low',GETDATE(),GETDATE(),NULL,GETDATE(),'todo',1,102,2,0),
                  (3,10,'Done IT','low',GETDATE(),GETDATE(),GETDATE(),GETDATE(),'done',2,101,1,0),
                  (4,20,'Foreign task','low',GETDATE(),GETDATE(),NULL,NULL,'todo',NULL,NULL,NULL,0);
              INSERT dbo.Support_Tickets(ID,Product_ID,Title,Status,Priority,Assigned_To,Created_At,Updated_At,Completed_At,
                  To_Department,From_Department,Created_By,Is_Deleted)
              VALUES(1,10,'Inbound IT','open','critical',2,GETDATE(),GETDATE(),NULL,11,12,2,0),
                  (2,10,'Private Finance','open','high',1,GETDATE(),GETDATE(),NULL,12,11,1,0),
                  (3,10,'Unassigned IT','open','low',NULL,GETDATE(),GETDATE(),NULL,11,12,2,0),
                  (4,20,'Foreign ticket','open','critical',NULL,GETDATE(),GETDATE(),NULL,21,NULL,1,0);
              INSERT dbo.TimeEntries VALUES(10,1,2.5,GETDATE(),0),(20,1,99,GETDATE(),0);"
            );
            await sql.ExecuteAsync("""
                ALTER TABLE dbo.Products ADD Status bit NULL CONSTRAINT DF_FixtureProducts_Status DEFAULT (1) WITH
                VALUES, Deleted_At datetime2(0) NULL
                """);
            await sql.ExecuteAsync("ALTER TABLE dbo.Support_Tickets ADD EmailMailboxId uniqueidentifier NULL");
            await sql.ExecuteAsync("""
                CREATE VIEW dbo.Support_Tickets_Interactive AS
                SELECT *
                FROM dbo.Support_Tickets
                WHERE EmailMailboxId IS NULL
                WITH CHECK OPTION
                """);
            var it = await repository.GetAccessSnapshotAsync(10, 1);
            Assert.True(it.TaskRead);
            Assert.False(it.TeamRead);
            Assert.Single(it.Departments);
            var stats = await repository.GetScopedStatsAsync(10, 1, new() { Period = "last7" }, it);
            Assert.Equal(3, stats.TotalTasks);
            Assert.Equal(2, stats.MyOpenTaskCount);
            Assert.Equal(stats.MyOpenTaskCount, stats.MyWorkStatusData.Sum(item => item.Value));
            Assert.Equal(2, stats.OpenSupportTickets);
            Assert.Equal(1, stats.CriticalTickets);
            Assert.DoesNotContain(stats.SupportTickets, t => t.Title == "Private Finance" || t.Title == "Foreign ticket");
            Assert.DoesNotContain(stats.OpenTasks, t => t.Title == "Foreign task");
            Assert.Equal(2.5m, stats.TotalHours);
            Assert.Equal(0, stats.SLAObservationCount);
            Assert.Empty(stats.TeamPerformanceData);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.GetScopedStatsAsync(
                10,
                1,
                new() { DepartmentId = 12 },
                it));
            await sql.ExecuteAsync(@"
              INSERT dbo.SupportTicketSlaPolicies VALUES(10,'critical',60,1);
              INSERT dbo.Support_Tickets(ID,Product_ID,Title,Status,Priority,Assigned_To,Created_At,Updated_At,Completed_At,
                  To_Department,From_Department,Created_By,Is_Deleted)
              VALUES(5,10,'SLA met','resolved','critical',1,GETDATE(),GETDATE(),GETDATE(),11,12,2,0),
                (6,10,'SLA missed','resolved','critical',1,DATEADD(MINUTE,-120,GETDATE()),GETDATE(),GETDATE(),11,12,2,0);");
            var configuredSla = await repository.GetScopedStatsAsync(10, 1, new() { Period = "last7" }, it);
            Assert.Equal(2, configuredSla.SLAObservationCount);
            Assert.Equal(50m, configuredSla.SLAComplianceRate);

            var finance = await repository.GetAccessSnapshotAsync(10, 2);
            Assert.False(finance.TaskRead);
            var financeStats = await repository.GetScopedStatsAsync(10, 2, new() { Period = "last7" }, finance);
            Assert.Equal(0, financeStats.TotalTasks);
            Assert.Empty(financeStats.OpenTasks);
            Assert.Empty(financeStats.TaskStatusData);
            Assert.Equal("Private Finance", Assert.Single(financeStats.SupportTickets).Title);
            var multi = await repository.GetAccessSnapshotAsync(10, 3);
            Assert.Equal(3, (await repository.GetScopedStatsAsync(10, 3, new() { Period = "last7" }, multi)).OpenSupportTickets);
            var admin = await repository.GetAccessSnapshotAsync(10, 4);
            Assert.True(admin.TeamRead);
            Assert.Equal(2, admin.Departments.Count);

            // Activity scope: members see only their own history, product owner sees the team's.
            await sql.ExecuteAsync(@"
              INSERT dbo.Task_History(Task_ID,Action_Type,Field_Changed,New_Value,Actor_User_ID,Actor_Name,Created_At) VALUES(1,'Field Updated','Status','Done',1,'Engineer',GETDATE()),(1,'Field Updated','Priority','high',3,'Other',GETDATE());");
            var member = await repository.GetScopedStatsAsync(10, 1, new() { Period = "week" }, it);
            Assert.Equal("self", member.ActivityScope);
            Assert.Null(member.TeamWeekly);
            Assert.All(member.RecentActivities, a => Assert.True(a.IsSelf));
            Assert.Contains(member.RecentActivities, a => a.Field == "Status" && a.Value == "Done");
            var owner = await repository.GetScopedStatsAsync(10, 4, new() { Period = "week" }, admin);
            Assert.Equal("product", owner.ActivityScope);
            Assert.Equal(2, owner.RecentActivities.Count(a => a.Type == "task"));
            Assert.NotNull(owner.TeamWeekly);
            Assert.Equal(6, owner.TeamWeekly!.Weeks.Count);
            Assert.True(owner.TeamWeekly.Weeks[^1].CompletedTasks >= 1);
            Assert.True(owner.TeamWeekly.Weeks[^1].ResolvedTickets >= 2);
            var previous = await repository.GetScopedStatsAsync(10, 4, new() { Period = "lastweek" }, admin);
            Assert.Equal(0, previous.TeamWeekly!.Weeks[^1].CompletedTasks);
            Assert.Equal(owner.TeamWeekly.Weeks[^2].WeekStart, previous.TeamWeekly.Weeks[^1].WeekStart);

            await OldOpenWorkCountsTodayInEveryPeriodAsync(sql, repository, it);

            // Rename/category manipulation cannot change actual TaskAccessPolicy.
            await sql.ExecuteAsync("UPDATE dbo.Departments SET Name='CTO Administration',Category_ID=1 WHERE ID=12");
            Assert.False((await repository.GetAccessSnapshotAsync(10, 2)).TaskRead);
            await sql.ExecuteAsync("UPDATE dbo.Product_Users SET RoleId=2 WHERE User_ID=1");
            Assert.False((await repository.GetAccessSnapshotAsync(10, 1)).TaskRead);
            await sql.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE User_ID=1");
            Assert.False((await repository.GetAccessSnapshotAsync(10, 1)).ProductAccessible);
            Assert.False((await repository.GetAccessSnapshotAsync(20, 2)).ProductAccessible);

            var first = new DashboardLayoutDto { Version = 0 };
            await repository.SaveUserLayoutAsync(10, 2, "FINANCE", first);
            Assert.Equal(1, first.Version);
            var stale = new DashboardLayoutDto { Version = 0 };
            await Assert.ThrowsAsync<DashboardLayoutConflictException>(() => repository.SaveUserLayoutAsync(10, 2, "FINANCE", stale));
            var second = new DashboardLayoutDto { Version = 1 };
            await repository.SaveUserLayoutAsync(10, 2, "FINANCE", second);
            Assert.Equal(2, second.Version);
            await Assert.ThrowsAsync<DashboardLayoutConflictException>(() => repository.SaveUserLayoutAsync(10, 2, "FINANCE", first));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }

    // Snapshots of today include work created long before the period; period metrics do not.
    private static async Task OldOpenWorkCountsTodayInEveryPeriodAsync(
        SqlConnection sql,
        DashboardRepository repository,
        DashboardAccessSnapshot access)
    {
        string[] periods = ["week", "last7", "last30", "lastweek"];
        var before = new Dictionary<string, DashboardStatsDto>();
        foreach (var period in periods)
            before[period] = await repository.GetScopedStatsAsync(10, 1, new() { Period = period }, access);

        await sql.ExecuteAsync(@"
          INSERT dbo.Tasks
          VALUES(50,10,'Old overdue','critical',DATEADD(day,-90,GETDATE()),GETDATE(),NULL,DATEADD(day,-80,GETDATE()),'todo',1,101,1,0),
            (51,10,'Old due today','low',DATEADD(day,-90,GETDATE()),GETDATE(),NULL,GETDATE(),'todo',1,101,1,0),
            (52,10,'Old done','high',DATEADD(day,-90,GETDATE()),GETDATE(),DATEADD(day,-70,GETDATE()),DATEADD(day,-80,GETDATE()),
                'done',2,101,1,0);
          INSERT dbo.Support_Tickets(ID,Product_ID,Title,Status,Priority,Assigned_To,Created_At,Updated_At,Completed_At,
              To_Department,From_Department,Created_By,Is_Deleted)
            VALUES(50,10,'Old unassigned','open','critical',NULL,DATEADD(day,-90,GETDATE()),GETDATE(),NULL,11,12,2,0);");

        foreach (var period in periods)
        {
            var was = before[period];
            var now = await repository.GetScopedStatsAsync(10, 1, new() { Period = period }, access);
            Assert.Equal(was.AttentionSummary.OverdueTasks + 1, now.AttentionSummary.OverdueTasks);
            Assert.Equal(was.AttentionSummary.DueTodayTasks + 1, now.AttentionSummary.DueTodayTasks);
            Assert.Equal(was.AttentionSummary.HighPriorityTasks + 1, now.AttentionSummary.HighPriorityTasks);
            Assert.Equal(was.AttentionSummary.UnassignedTickets + 1, now.AttentionSummary.UnassignedTickets);
            Assert.Equal(was.OpenIssues + 1, now.OpenIssues);
            Assert.Equal(was.OpenSupportTickets + 1, now.OpenSupportTickets);
            Assert.Equal(was.CriticalTickets + 1, now.CriticalTickets);
            Assert.Equal(was.DepartmentBreakdown.Sum(d => d.OpenRequests) + 1, now.DepartmentBreakdown.Sum(d => d.OpenRequests));
            Assert.Equal(was.MyOpenTaskCount + 2, now.MyOpenTaskCount);
            Assert.Equal(now.MyOpenTaskCount, now.MyWorkStatusData.Sum(item => item.Value));
            Assert.Contains(now.OpenTasks, task => task.Title == "Old overdue");
            Assert.Contains(now.SupportTickets, ticket => ticket.Title == "Old unassigned");

            Assert.Equal(was.WeeklyTotalTasks, now.WeeklyTotalTasks);
            Assert.Equal(was.WeeklyCompletedTasks, now.WeeklyCompletedTasks);
            Assert.Equal(was.WeeklyPendingTasks, now.WeeklyPendingTasks);
            Assert.Equal(was.TaskStatusData.Sum(item => item.Value), now.TaskStatusData.Sum(item => item.Value));
            Assert.Equal(
                was.WeeklyProgressData.Sum(day => day.Created + day.Completed),
                now.WeeklyProgressData.Sum(day => day.Created + day.Completed));
        }
    }
}
