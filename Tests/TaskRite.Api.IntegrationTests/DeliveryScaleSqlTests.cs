using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.DeliveryControl;
using TaskRite.Api.Infrastructure.SupportTickets;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// A separate exact-name, marked database. Never takes the application's configured connection.
public sealed class DeliveryScaleSqlTests
{
    [Fact]
    [Trait("Category", "PilotSql")]
    public async Task More_than_10000_rows_keep_summary_pages_and_visibility_consistent()
    {
        var target = DockerTestEnvironment.NewDatabaseTarget("DeliveryScale");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        try
        {
            var connectionString = target.ConnectionString;
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await DockerTestEnvironment.VerifyActualAsync(connection);
            await CurrentRuntimeFixture.ExecuteAsync(connection, "/work/Tests/TestInfrastructure/DeliveryScaleFixture.sql");
            await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
            var now = new DateTime(2026, 10, 17, 12, 0, 0);
            // This fixture schema is dedicated to the real Delivery SQL query, not a product schema migration.
            await connection.ExecuteAsync("""
                INSERT Users(ID) VALUES(7),(8);
                INSERT Products(ID,Manager_User_ID,Owner_User_ID) VALUES(1,100,100),(2,200,200);
                INSERT ProductRoles(Id,Name,CanManageMembers,[Key]) VALUES(5,'software_developer',0,'software-developer');
                INSERT Product_Users(Product_ID,User_ID,Role,RoleId,IS_DELETED)
                VALUES(1,7,'software_developer',5,0),(2,8,'software_developer',5,0),(2,7,'software_developer',5,0);
                INSERT Department_Users VALUES(10,7,0),(30,7,0);
                INSERT INTO ProductColumns VALUES (1,1,'Open','Open','open');
                INSERT INTO Departments(ID,Product_ID,Name) VALUES (10,1,'visible'),(20,1,'hidden'),(30,2,'foreign');
                ;
                WITH n AS (SELECT TOP(10051) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) Id FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT INTO Tasks(Id,ProductId,Title,Priority,DueDate,ProductColumnId,IsDeleted)
                SELECT Id,1,CONCAT('task-',Id),'medium',DATEADD(day,10,@Now),1,0 FROM n;
                UPDATE Tasks SET DueDate=DATEADD(day,-1,@Now),Title='critical-tail' WHERE Id=10051;
                INSERT INTO Tasks(Id,ProductId,Title,Priority,DueDate,ProductColumnId,IsDeleted)
                VALUES (20001,2,'foreign-task','critical',DATEADD(day,-10,@Now),1,0);
                ;
                WITH n AS (SELECT TOP(10051) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) Id FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT INTO Support_Tickets(ID,Product_ID,Title,Priority,Status,Created_At,From_Department,To_Department,Is_Deleted)
                SELECT Id,1,CONCAT('ticket-',Id),'medium','open',@Now,10,10,0 FROM n;
                UPDATE Support_Tickets SET Created_At=DATEADD(day,-10,@Now),Title='sla-tail' WHERE ID=10051;
                INSERT INTO Support_Tickets(ID,Product_ID,Title,Priority,Status,Created_At,From_Department,To_Department,Is_Deleted)
                VALUES(20001,1,'hidden-ticket','critical','open',DATEADD(day,-10,@Now),20,20,0),
                    (20002,2,'foreign-ticket','critical','open',DATEADD(day,-10,@Now),30,30,0);
                """, new { Now = now }, tx);
            async Task<DeliveryControlResponse> Run(DeliveryControlRequest request, int[]? departments = null, int product = 1)
                => await DeliveryControlQuery.ExecuteAsync(connection, tx, product, 7, departments ?? [10],
                    new Dictionary<string, SupportTicketSlaPolicy>(), request, now, InstallationTimeZone.Utc, [], default);
            var first = await Run(new());
            var last = await Run(new() { TaskPage = 503, TicketPage = 503 });
            Assert.Equal(10051, first.Tasks.TotalCount);
            Assert.Equal(10051, first.Tickets.TotalCount);
            Assert.Equal(1, first.Summary.OverdueTasks);
            Assert.Equal(1, first.Summary.SlaBreached);
            Assert.Equal(first.Summary.SlaBreached, last.Summary.SlaBreached);
            Assert.Equal(11, last.Tasks.Items.Count);
            Assert.Equal(11, last.Tickets.Items.Count);
            Assert.DoesNotContain(first.Attention, item => item.Title.Contains("foreign") || item.Title.Contains("hidden"));
            var filtered = await Run(new() { Search = "sla-tail", Risk = "critical", Status = "open", TicketPage = 999 });
            Assert.Empty(filtered.Tickets.Items);
            Assert.Equal(1, filtered.Tickets.TotalCount);
            Assert.Equal(1, filtered.Summary.SlaBreached);
            var empty = await Run(new() { TaskPage = int.MaxValue, TicketPage = int.MaxValue, Search = "missing" });
            Assert.Empty(empty.Tasks.Items);
            Assert.Equal(0, empty.Summary.SlaBreached);
            var noDepartment = await Run(new(), []);
            Assert.Equal(0, noDepartment.Tickets.TotalCount); // No implicit all-department fallback.
            var foreign = await Run(new(), [10], 2);
            Assert.Equal(1, foreign.Tasks.TotalCount);
            Assert.Equal(0, foreign.Tickets.TotalCount);
            await tx.RollbackAsync(); // Synthetic rows only; existing marked fixture schema remains.

            // Now exercise the real service's product, permission and department checks on committed synthetic rows.
            await connection.ExecuteAsync("""
                INSERT INTO Users(ID) VALUES(7),(8);
                INSERT INTO Accounts(Id,OwnerUserId) VALUES(10,7),(20,7),(30,8);
                INSERT INTO Products(ID,Manager_User_ID,Owner_User_ID) VALUES (1,100,100),(2,200,200);
                INSERT INTO ProductRoles(Id,Name,CanManageMembers,[Key]) VALUES (5,'software_developer',0,'software-developer');
                INSERT INTO Product_Users(Product_ID,User_ID,Role,RoleId,IS_DELETED)
                VALUES (1,7,'software_developer',5,0),(2,8,'software_developer',5,0);
                INSERT INTO Product_User_Permissions VALUES (1,7,1),(2,8,1);
                INSERT INTO Departments(ID,Product_ID,Name) VALUES (10,1,'visible'),(20,1,'hidden'),(30,2,'foreign');
                INSERT INTO Department_Users VALUES (10,7,0),(30,8,0);
                INSERT INTO Support_Tickets(ID,Product_ID,Title,Priority,Status,Created_At,From_Department,To_Department,Is_Deleted)
                VALUES (1,1,'visible','medium','open',GETDATE(),10,10,0),
                    (2,1,'hidden','critical','open',DATEADD(day,-10,GETDATE()),20,20,0),
                    (3,2,'foreign','critical','open',DATEADD(day,-10,GETDATE()),30,30,0);
                """);
            var config = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connectionString }).Build();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var access = new ProductAccessService(config);
            var service = new DeliveryControlService(config, new CurrentUser(), access,
                new SupportTicketListRepository(config));
            var scoped = await service.GetAsync(1, new());
            Assert.Single(scoped.Tickets.Items);
            Assert.Equal("visible", scoped.Tickets.Items[0].Title);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetAsync(2, new()));
            await connection.ExecuteAsync(
                "UPDATE Product_User_Permissions SET Can_Access_Delivery_Control=0 WHERE Product_ID=1 AND User_ID=7");
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetAsync(1, new()));

            await connection.ExecuteAsync("INSERT INTO AccountUsers(AccountId,UserId,IsDeleted) VALUES (10,7,0),(20,7,0),(30,8,0)");
            async Task<DefaultHttpContext> BillingScope(string? selected, int user = 7)
            {
                var http = new DefaultHttpContext();
                http.Request.Path = "/api/billing/current";
                http.Response.Body = new MemoryStream();
                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.NameIdentifier, user.ToString()) }, "test"));
                if (selected != null)
                    http.Request.Headers["X-TaskRite-Account-Id"] = selected;
                var saasConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["ConnectionStrings:Default"] = connectionString, ["Deployment:Mode"] = "SaaS" }).Build();
                await new AccountScopeMiddleware(_ => Task.CompletedTask).InvokeAsync(http, saasConfig);
                return http;
            }
            Assert.Equal(409, (await BillingScope(null)).Response.StatusCode);
            Assert.Equal(403, (await BillingScope("30")).Response.StatusCode);
            Assert.Equal(10, (await BillingScope("10")).Items[AccountScopeSelection.ItemKey]);
            Assert.Equal(20, (await BillingScope("20")).Items[AccountScopeSelection.ItemKey]);
            Assert.Equal(403, (await BillingScope("20", 8)).Response.StatusCode);
            await connection.ExecuteAsync("UPDATE AccountUsers SET IsDeleted=1 WHERE AccountId=10 AND UserId=7");
            Assert.Equal(403, (await BillingScope("10")).Response.StatusCode);
        }
        finally
        {
            await DockerTestEnvironment.DropDatabaseAsync(target);
        }
    }

    private sealed class CurrentUser : ICurrentUserService
    {
        public int UserId => 7;
        public bool IsAuthenticated => true;
    }
}
