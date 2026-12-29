using Dapper;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Infrastructure.CustomerTicketing;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class CustomerPortalSqlTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Portal_internal_content_count_and_timestamp_are_hidden_but_operations_keep_internal_notes()
    {
        await using var d = await Data.Create(sql);
        var repo = new CustomerTicketingRepository(sql.Configuration);
        var portal = new CustomerTicketPortalRepository(sql.Configuration);
        var session = await portal.GetPortalSessionAsync(d.HashA);
        Assert.NotNull(session);
        var ticket = Assert.Single(session.tickets);
        Assert.Single(ticket.Messages);
        Assert.Equal("PUBLIC_A", ticket.Messages[0].MessageBody);
        Assert.Equal(1, ticket.MessageCount);
        Assert.Equal(new DateTime(2026, 1, 1), session.customer.LastMessageAt);
        Assert.Equal(new DateTime(2026, 1, 1), ticket.LastMessageAt);
        var report = await repo.GetReportAsync(d.Tenant.ProductAId);
        var reported = Assert.Single(report.Tickets).Messages;
        Assert.Equal(2, reported.Count); // Operation-side note visibility is unchanged.
        Assert.False(reported.Single(m => m.MessageBody == "PUBLIC_A").IsInternal);
        Assert.True(reported.Single(m => m.MessageBody != "PUBLIC_A").IsInternal);
        var portalJson = System.Text.Json.JsonSerializer.Serialize(CustomerTicketPortalProjection.ToPortalSession(session));
        Assert.DoesNotContain("INTERNAL", portalJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Report_loads_more_tickets_than_sql_server_accepts_parameters()
    {
        const int tickets = 2200;
        await using var d = await Data.Create(sql);
        await using var c = await sql.OpenConnectionAsync();
        await c.ExecuteAsync(@"
            INSERT dbo.CustomerTickets(ProductId,CustomerId,Subject,Description,Status,Priority,CreatedAt)
            SELECT TOP(@tickets) @product,@customer,N'Bulk',N'Bulk','open','medium','2026-01-01' FROM sys.all_columns;
            INSERT dbo.CustomerTicketMessages(TicketId,SenderType,SenderName,MessageBody,CreatedAt,IsInternal)
            SELECT Id,'customer','Fixture','Bulk message','2026-01-02',0 FROM dbo.CustomerTickets WHERE CustomerId=@customer AND Subject=N'Bulk';",
            new { tickets, product = d.Tenant.ProductAId, customer = d.CustomerA });
        var report = await new CustomerTicketingRepository(sql.Configuration).GetReportAsync(d.Tenant.ProductAId);
        var bulk = report.Tickets.Where(t => t.Subject == "Bulk").ToList();
        Assert.Equal(tickets, bulk.Count);
        Assert.All(bulk, t => Assert.Equal("Bulk message", Assert.Single(t.Messages).MessageBody));
    }

    [Fact]
    public async Task Public_reply_waits_for_the_customer_and_an_internal_note_does_not()
    {
        await using var d = await Data.Create(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new CustomerTicketingRepository(sql.Configuration);
        Task<string?> Status()
            => c.ExecuteScalarAsync<string>("SELECT Status FROM dbo.CustomerTickets WHERE Id=@id", new { id = d.TicketA });
        Assert.True(await repo.AddInternalMessageAsync(
            d.Tenant.ProductAId,
            d.TicketA,
            d.Tenant.ManagerAUserId,
            "Agent",
            CustomerTicketSenderTypes.Operations,
            "Note"));
        Assert.Equal("open", await Status());
        var replied = await repo.AddOperationsMessageAsync(
            d.Tenant.ProductAId,
            d.TicketA,
            d.Tenant.ManagerAUserId,
            "Agent",
            new() { MessageBody = "Answer", Status = "waiting-on-customer" });
        Assert.Equal("waiting-on-customer", replied!.Status);
        Assert.Equal("waiting-on-customer", await Status());
    }

    [Fact]
    public async Task Foreign_parent_link_does_not_enter_report_or_portal_aggregates_or_mutate_foreign_ticket()
    {
        await using var d = await Data.Create(sql);
        await using var c = await sql.OpenConnectionAsync();
        var foreign = await d.Ticket(d.Tenant.ProductBId, d.CustomerA, "FOREIGN_PARENT_LINK");
        var repo = new CustomerTicketingRepository(sql.Configuration);
        var portal = new CustomerTicketPortalRepository(sql.Configuration);
        var session = await portal.GetPortalSessionAsync(d.HashA);
        Assert.NotNull(session);
        Assert.Equal(1, session.customer.TotalTicketCount);
        var report = await repo.GetReportAsync(d.Tenant.ProductBId);
        Assert.DoesNotContain(report.Tickets, t => t.Id == foreign);
        var before = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.CustomerTicketMessages WHERE TicketId=@foreign",
            new { foreign });
        Exception? error = null;
        object? result = null;
        try
        {
            result = await portal.AddPortalMessageAsync(d.HashA, foreign, new() { MessageBody = "MUST_NOT_PERSIST" });
        }
        catch (Exception e)
        {
            error = e;
        }
        var after = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.CustomerTicketMessages WHERE TicketId=@foreign",
            new { foreign });
        Assert.True(
            before == after && result is null && error is null,
            $"Foreign portal mutation: message delta={after - before}, exception={error?.GetType().Name}, returned={result is not null}");
        Assert.Equal(
            "open",
            await c.ExecuteScalarAsync<string>("SELECT Status FROM dbo.CustomerTickets WHERE Id=@foreign", new { foreign }));
    }

    [Fact]
    public async Task Disabled_product_and_rotated_or_inactive_portal_key_cannot_read_or_create()
    {
        await using var d = await Data.Create(sql);
        await using var c = await sql.OpenConnectionAsync();
        var customers = new CustomerTicketCustomerRepository(sql.Configuration);
        var portal = new CustomerTicketPortalRepository(sql.Configuration);
        Assert.NotNull(await portal.GetPortalSessionAsync(d.HashA));
        var next = CustomerPortalAccessKey.Hash(Guid.NewGuid().ToString("N"));
        Assert.True(await customers.UpdateCustomerAccessKeyAsync(d.Tenant.ProductAId, d.CustomerA, d.Tenant.ManagerAUserId, next));
        Assert.Null(await portal.GetPortalSessionAsync(d.HashA));
        Assert.Null(await portal.CreatePortalTicketAsync(d.HashA, new() { Subject = "Denied", Description = "Denied" }));
        Assert.NotNull(await portal.GetPortalSessionAsync(next));
        var before = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.CustomerTickets WHERE CustomerId=@id",
            new { id = d.CustomerA });
        await c.ExecuteAsync("UPDATE dbo.Products SET Status=0 WHERE ID=@id", new { id = d.Tenant.ProductAId });
        Assert.Null(await portal.GetPortalSessionAsync(next));
        Assert.Null(await portal.CreatePortalTicketAsync(next, new() { Subject = "Denied", Description = "Denied" }));
        Assert.Null(await portal.AddPortalMessageAsync(next, d.TicketA, new() { MessageBody = "Denied" }));
        Assert.Equal(
            before,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CustomerTickets WHERE CustomerId=@id", new { id = d.CustomerA }));
        await c.ExecuteAsync("""
            UPDATE dbo.Products
            SET Status=1
            WHERE ID=@id;
            UPDATE dbo.CustomerTicketCustomers
            SET IsActive=0
            WHERE Id=@customer
            """, new { id = d.Tenant.ProductAId, customer = d.CustomerA });
        Assert.Null(await portal.GetPortalSessionAsync(next));
    }

    internal sealed class Data : IAsyncDisposable
    {
        private readonly SqlServerIntegrationFixture sql;
        public TenantIsolationSqlFixture Tenant = null!;

        public string KeyA = Guid.NewGuid().ToString("N")
            + Guid.NewGuid().ToString("N"), KeyB = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

        public string HashA => CustomerPortalAccessKey.Hash(KeyA);
        public string HashB => CustomerPortalAccessKey.Hash(KeyB);
        public int CustomerA, CustomerB, TicketA, TicketB;
        private readonly List<int> customers = [], tickets = [];

        private Data(SqlServerIntegrationFixture sql)
        {
            this.sql = sql;
        }

        public static async Task<Data> Create(SqlServerIntegrationFixture sql)
        {
            var d = new Data(sql);
            d.Tenant = await TenantIsolationSqlFixture.CreateAsync(sql);
            try
            {
                var repo = new CustomerTicketCustomerRepository(sql.Configuration);
                d.CustomerA = await repo.CreateCustomerAsync(
                    d.Tenant.ProductAId,
                    d.Tenant.ManagerAUserId,
                    new() { CompanyName = "A", ContactName = "A", ContactEmail = "a@fixture.invalid" },
                    d.HashA);
                d.customers.Add(d.CustomerA);
                d.CustomerB = await repo.CreateCustomerAsync(
                    d.Tenant.ProductBId,
                    d.Tenant.OutsiderBUserId,
                    new() { CompanyName = "B", ContactName = "B", ContactEmail = "b@fixture.invalid" },
                    d.HashB);
                d.customers.Add(d.CustomerB);
                d.TicketA = await d.Ticket(d.Tenant.ProductAId, d.CustomerA, "VISIBLE_A");
                d.TicketB = await d.Ticket(d.Tenant.ProductBId, d.CustomerB, "SECRET_B");
                await using var c = await sql.OpenConnectionAsync();
                await c.ExecuteAsync("""
                    INSERT dbo.CustomerTicketMessages(TicketId,SenderType,SenderName,MessageBody,CreatedAt,IsInternal)
                    VALUES(@id,'operations','Fixture','PUBLIC_A','2026-01-01',0),
                        (@id,'operations','Fixture','INTERNAL_CANARY','2026-01-02',1);
                    UPDATE CustomerTickets
                    SET LastMessageAt='2026-01-02'
                    WHERE Id=@id
                    """, new { id = d.TicketA });
                return d;
            }
            catch
            {
                await d.DisposeAsync();
                throw;
            }
        }

        public async Task<int> Ticket(int product, int customer, string title)
        {
            await using var c = await sql.OpenConnectionAsync();
            var id = await c.ExecuteScalarAsync<int>("""
                INSERT dbo.CustomerTickets(ProductId,CustomerId,Subject,Description,Status,Priority,CreatedByType,
                    LastMessageAt) OUTPUT INSERTED.Id
                VALUES(@product,@customer,@title,'Synthetic','open','medium','customer','2026-01-01')
                """, new { product, customer, title });
            tickets.Add(id);
            return id;
        }

        public async ValueTask DisposeAsync()
        {
            await using (var c = await sql.OpenConnectionAsync())
            {
                if (customers.Count > 0)
                    await c.ExecuteAsync("""
                        DELETE dbo.CustomerTicketMessages
                        WHERE TicketId IN (SELECT Id FROM dbo.CustomerTickets WHERE CustomerId IN @customers);
                        DELETE dbo.CustomerTickets
                        WHERE CustomerId IN @customers
                        """, new { customers });
                if (customers.Count > 0)
                    await c.ExecuteAsync("DELETE dbo.CustomerTicketCustomers WHERE Id IN @customers", new { customers });
            }
            if (Tenant is not null)
            {
                await using (var owned = await sql.OpenConnectionAsync())
                    await owned.ExecuteAsync(
                        "DELETE dbo.RefreshTokens WHERE UserId IN @ids",
                        new { ids = new[] { Tenant.ManagerAUserId, Tenant.MemberAUserId, Tenant.ViewerAUserId, Tenant.OutsiderBUserId } });
                await Tenant.DisposeAsync();
            }
        }
    }
}
