using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.SupportTickets;
using TaskRite.DatabaseMigrator;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public class ConversionSchemaIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    readonly SqlServerIntegrationFixture fixture;

    public ConversionSchemaIntegrationTests(SqlServerIntegrationFixture fixture)
    {
        this.fixture = SqlServerIntegrationFixture.ForOwnedCatalog(fixture.ConnectionString);
    }

    internal static string Root
    {
        get
        {
            var p = new DirectoryInfo(AppContext.BaseDirectory);
            while (p != null && !File.Exists(Path.Combine(p.FullName, "TaskRite.Api.csproj")))
                p = p.Parent;
            return p?.FullName ?? throw new InvalidOperationException("Source root missing");
        }
    }

    internal static string Migrations => Path.Combine(Root, "database", "migrations");

    [Fact]
    public async Task RealMigrationChainCreatesContractAndRunnerRerunIsStable()
    {
        var target = DockerTestEnvironment.NewDatabaseTarget("CleanConversion");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        try
        {
            var cleanFixture = SqlServerIntegrationFixture.ForOwnedDocker(target.ConnectionString);
            await new MigrationRunner(TextWriter.Null).RunAsync(new()
            {
                ConnectionString = cleanFixture.ConnectionString,
                MigrationsDirectory = Migrations
            });
            await using var c = await cleanFixture.OpenConnectionAsync();
            var expected = MigrationDiscovery.Discover(Migrations);
            Assert.Equal(expected.Count, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM SchemaMigrations"));
            Assert.Equal(
                1,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM SchemaMigrations WHERE MigrationId='0031_support_ticket_task_links_contract'"));
            Assert.Equal(
                6,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID('dbo.SupportTicketTaskLinks')"));
            Assert.Equal(4, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM sys.foreign_keys
                WHERE parent_object_id=OBJECT_ID('dbo.SupportTicketTaskLinks')
                AND delete_referential_action=0 AND update_referential_action=0
                AND is_not_trusted=0
                """));
            await new MigrationRunner(TextWriter.Null).RunAsync(new()
            {
                ConnectionString = cleanFixture.ConnectionString,
                MigrationsDirectory = Migrations
            });
            Assert.Equal(expected.Count, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM SchemaMigrations"));
        }
        finally
        {
            await DockerTestEnvironment.DropDatabaseAsync(target);
        }
    }

    [Fact]
    public async Task RepeatedAndConcurrentConversionsRemainOneToManyAndPersistBothHistoriesAndNotifications()
    {
        await using var scope = await ConversionScope.Create(fixture);
        var first = await scope.Convert();
        var second = await scope.Convert();
        var concurrent = await Task.WhenAll(scope.Convert(), scope.Convert());
        Assert.Equal(4, new[] { first.TaskId, second.TaskId, concurrent[0].TaskId, concurrent[1].TaskId }.Distinct().Count());
        Assert.Equal(4, (await scope.Repository.GetLinkedTasksAsync(scope.Data.ProductAId, scope.Ticket)).Count);
        await using var c = await fixture.OpenConnectionAsync();
        Assert.Equal(4, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM SupportTicketTaskLinks l
            JOIN Tasks t ON t.Id=l.TaskId AND t.ProductId=l.ProductId
            WHERE l.TicketId=@id AND l.ProductId=@product
            """, new { id = scope.Ticket, product = scope.Data.ProductAId }));
        Assert.Equal(4, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Task_History
            WHERE Task_ID IN (SELECT TaskId FROM SupportTicketTaskLinks WHERE TicketId=@id)
            AND Action_Type='Task Created'
            """, new { id = scope.Ticket }));
        Assert.Equal(4, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Support_Ticket_History
            WHERE Ticket_ID=@id AND Action_Type='task_created'
            """, new { id = scope.Ticket }));
        Assert.Equal(
            4,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messages WHERE User_ID=@id", new { id = scope.Data.UserBId }));
        Assert.All(scope.Sink.Messages, m =>
        {
            Assert.Equal(0, m.ProductId);
            Assert.Equal(new[] { scope.Data.UserBId }, m.UserIds);
            Assert.Equal("task-assigned", m.Icon);
        });
        var taskCount = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tasks WHERE ProductId=@p", new { p = scope.Data.ProductAId });
        await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync("""
            INSERT INTO SupportTicketTaskLinks
            SELECT *
            FROM SupportTicketTaskLinks
            WHERE TicketId=@id AND TaskId=@task
            """, new { id = scope.Ticket, task = first.TaskId }));
        await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync("DELETE FROM Tasks WHERE Id=@id", new { id = first.TaskId }));
        Assert.Equal(
            taskCount,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tasks WHERE ProductId=@p", new { p = scope.Data.ProductAId }));
    }

    [Fact]
    public async Task HistoryFailureRollsBackTaskLinkAndTicketHistoryWithoutNotification()
    {
        await using var scope = await ConversionScope.Create(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var constraint = "ConversionRollback_" + Guid.NewGuid().ToString("N");
        await c.ExecuteAsync(
            $"ALTER TABLE Task_History WITH NOCHECK ADD CONSTRAINT [{constraint}] CHECK (Notes <> 'Created from support ticket #{scope.Ticket}')");
        var before = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tasks WHERE ProductId=@p", new { p = scope.Data.ProductAId });
        try
        {
            await Assert.ThrowsAsync<SqlException>(() => scope.Convert());
            Assert.Equal(
                before,
                await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tasks WHERE ProductId=@p", new { p = scope.Data.ProductAId }));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM SupportTicketTaskLinks WHERE TicketId=@id",
                    new { id = scope.Ticket }));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM Support_Ticket_History WHERE Ticket_ID=@id",
                    new { id = scope.Ticket }));
            Assert.Empty(scope.Sink.Messages);
        }
        finally
        {
            await c.ExecuteAsync($"ALTER TABLE Task_History DROP CONSTRAINT [{constraint}]");
        }
    }

    [Fact]
    public async Task WrongAccountTicketColumnAssigneeAndDepartmentAreRejectedBeforeWrites()
    {
        await using var scope = await ConversionScope.Create(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        var d = scope.Data;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.Repository.ConvertAsync(
            d.ProductBId,
            scope.Ticket,
            d.OutsiderUserId,
            scope.Request(),
            scope.Source));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.Repository.ConvertAsync(
            d.ProductAId,
            scope.Ticket,
            d.OutsiderUserId,
            scope.Request(),
            scope.Source));
        var bad = scope.Request();
        bad.AssigneeId = d.OutsiderUserId;
        bad.AssigneePrincipalId = null;
        await Assert.ThrowsAsync<ArgumentException>(() => scope.Repository.ConvertAsync(
            d.ProductAId,
            scope.Ticket,
            d.UserAId,
            bad,
            scope.Source));
        bad = scope.Request();
        bad.AssigneeId = d.UserAId;
        await Assert.ThrowsAsync<ArgumentException>(() => scope.Repository.ConvertAsync(
            d.ProductAId,
            scope.Ticket,
            d.UserAId,
            bad,
            scope.Source));
        bad = scope.Request();
        bad.ProductColumnId = await c.ExecuteScalarAsync<int>(
            "SELECT TOP 1 Id FROM ProductColumns WHERE ProductId=@p",
            new { p = d.ProductBId });
        await Assert.ThrowsAsync<ArgumentException>(() => scope.Repository.ConvertAsync(
            d.ProductAId,
            scope.Ticket,
            d.UserAId,
            bad,
            scope.Source));
        // Product membership without creator/assignee/department access is insufficient.
        await c.ExecuteAsync("""
            INSERT INTO Product_Users(Product_ID,User_ID,IS_DELETED,RoleId,Status,Role)
            VALUES(@p,@u,0,5,1,'DEVELOPER')
            """, new { p = d.ProductAId, u = d.OutsiderUserId });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.Repository.ConvertAsync(
            d.ProductAId,
            scope.Ticket,
            d.OutsiderUserId,
            scope.Request(),
            scope.Source));
        scope.ExtraRole = 900000 + d.UserBId;
        await c.ExecuteAsync("""
            INSERT INTO ProductRoles(Id,[Key],[Name],SortOrder,IsActive)
            VALUES(@id,@key,@key,999,1);
            UPDATE Product_Users
            SET RoleId=@id,Role='SUPPORT'
            WHERE Product_ID=@p AND User_ID=@u
            """, new { id = scope.ExtraRole, key = d.RunKey + "_support", p = d.ProductAId, u = d.UserBId });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scope.Repository.ConvertAsync(
            d.ProductAId,
            scope.Ticket,
            d.UserBId,
            scope.Request(),
            scope.Source));
        Assert.Empty(scope.Sink.Messages);
        Assert.Empty(await scope.Repository.GetLinkedTasksAsync(d.ProductAId, scope.Ticket));
    }

    [Fact]
    public async Task FailedDispatchAndRealtimeDoNotTurnCommittedConversionIntoFailure()
    {
        await using var scope = await ConversionScope.Create(fixture);
        var repository = new SupportTicketTaskConversionRepository(fixture.Configuration, new ThrowingNotification());
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new SupportTicketTaskConversionService(
            new CurrentUser(scope.Data.UserAId),
            new ProductAccessService(fixture.Configuration),
            repository,
            new ThrowingRealtime());
        var result = await service.ConvertAsync(scope.Data.ProductAId, scope.Ticket, scope.Request());
        Assert.True(result.Succeeded, result.Message);
        Assert.Single(await repository.GetLinkedTasksAsync(scope.Data.ProductAId, scope.Ticket));
        Assert.False((await service.ConvertAsync(scope.Data.ProductBId, scope.Ticket, scope.Request())).Succeeded);
    }

    sealed class CurrentUser(int id) : ICurrentUserService
    {
        public int UserId => id;
        public bool IsAuthenticated => true;
    }

    sealed class ThrowingNotification : INotificationDispatcher
    {
        public Task DispatchAsync(CreateNotificationMessage m, CancellationToken c = default)
            => throw new IOException("synthetic dispatch failure");
    }

    sealed class ThrowingRealtime : ISupportTicketRealtimeNotifier
    {
        public Task TicketChangedAsync(int p, int t, string a, CancellationToken c = default)
            => throw new IOException("synthetic realtime failure");
    }

    internal sealed class ConversionScope : IAsyncDisposable
    {
        readonly SqlServerIntegrationFixture fixture;
        public MobileTaskManagementFixture Data = null!;
        public int Ticket;
        public int ExtraRole;
        public int Department;
        public SupportTicketForTaskConversion Source = null!;
        public Sink Sink = null!;
        public SupportTicketTaskConversionRepository Repository = null!;

        ConversionScope(SqlServerIntegrationFixture f)
        {
            fixture = f;
        }

        public static async Task<ConversionScope> Create(SqlServerIntegrationFixture fixture)
        {
            var s = new ConversionScope(fixture);
            s.Data = await MobileTaskManagementFixture.CreateAsync(fixture);
            s.Sink = new Sink(fixture);
            s.Repository = new(fixture.Configuration, s.Sink);
            await using var c = await fixture.OpenConnectionAsync();
            s.Department = await c.ExecuteScalarAsync<int>("""
                INSERT Departments(Product_ID,Name,Is_Deleted)
                VALUES(@p,'Synthetic conversion department',0);
                SELECT CAST(SCOPE_IDENTITY() AS int)
                """, new { p = s.Data.ProductAId });
            await c.ExecuteAsync(
                "INSERT Department_Users(Department_ID,User_ID,Is_Deleted) VALUES(@department,@user,0)",
                new { department = s.Department, user = s.Data.UserAId });
            s.Ticket = await c.ExecuteScalarAsync<int>("""
                INSERT INTO Support_Tickets(Product_ID,Title,Created_By,Assigned_To,From_Department,Is_Deleted)
                VALUES(@p,'Conversion',@owner,@actor,@department,0);
                SELECT CAST(SCOPE_IDENTITY() AS int)
                """, new { p = s.Data.ProductAId, owner = s.Data.UserBId, actor = s.Data.UserAId, department = s.Department });
            s.Source = (await s.Repository.GetTicketAsync(s.Data.ProductAId, s.Ticket))!;
            return s;
        }

        public ConvertTicketToTaskDto Request()
            => new()
            {
                Title = "Converted task",
                ProductColumnId = Data.TodoColumnId,
                Assignee = "Mobile User B",
                AssigneeId = Data.UserBId,
                AssigneePrincipalId = Data.UserBPrincipalId,
                Priority = "medium"
            };

        public Task<TicketTaskConversionResult> Convert()
            => Repository.ConvertAsync(Data.ProductAId, Ticket, Data.UserAId, Request(), Source);

        public async ValueTask DisposeAsync()
        {
            await using var c = await fixture.OpenConnectionAsync();
            var ids = (await c.QueryAsync<int>(
                "SELECT TaskId FROM SupportTicketTaskLinks WHERE TicketId=@id",
                new { id = Ticket })).ToArray();
            await c.ExecuteAsync("""
                DELETE FROM SupportTicketTaskLinks
                WHERE TicketId=@id;
                DELETE FROM Support_Ticket_History
                WHERE Ticket_ID=@id;
                DELETE FROM Support_Tickets
                WHERE ID=@id
                """, new { id = Ticket });
            if (ids.Length > 0)
                await c.ExecuteAsync("DELETE FROM Task_History WHERE Task_ID IN @ids; DELETE FROM Tasks WHERE Id IN @ids", new { ids });
            await c.ExecuteAsync(
                "DELETE FROM Messages WHERE User_ID IN @ids",
                new { ids = new[] { Data.UserAId, Data.UserBId, Data.OutsiderUserId } });
            await c.ExecuteAsync("DELETE Department_Users WHERE Department_ID=@d;DELETE Departments WHERE ID=@d", new { d = Department });
            await Data.DisposeAsync();
            if (ExtraRole > 0)
                await c.ExecuteAsync("DELETE FROM ProductRoles WHERE Id=@id", new { id = ExtraRole });
        }
    }

    internal sealed class Sink : INotificationDispatcher
    {
        readonly NotificationDeliveryService delivery;
        public List<CreateNotificationMessage> Messages = new();

        public Sink(SqlServerIntegrationFixture f)
        {
            delivery = new(f.Configuration, new RecordingHubContext<GeneralHub>(), NullLogger<NotificationDeliveryService>.Instance);
        }

        public async Task DispatchAsync(CreateNotificationMessage m, CancellationToken ct = default)
        {
            lock (Messages)
                Messages.Add(m);
            await delivery.SendNotificationAsync(m, ct);
        }
    }
}
