using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Infrastructure.CustomerTicketing;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>Characterizes existing repository behavior; does not certify the unknown production view.</summary>
public sealed class ReportingQueryAcceptanceTests
{
    [Fact]
    public async Task ExistingReportingQueriesExposeDeletionStatusAndLastMessageRuleDifferences()
    {
        await using var database = await AcceptanceDatabase.CreateAsync();
        await using var sql = new SqlConnection(database.Connection);
        var a = await sql.ExecuteScalarAsync<int>("""
            INSERT dbo.CustomerTicketCustomers(ProductId,CompanyName,ContactName,ContactEmail,AccessKeyHash) OUTPUT INSERTED.Id
            VALUES(100,N'Synthetic A',N'A',N'a@example.invalid',N'synthetic-a');
            """);
        var b = await sql.ExecuteScalarAsync<int>("""
            INSERT dbo.CustomerTicketCustomers(ProductId,CompanyName,ContactName,ContactEmail,AccessKeyHash) OUTPUT INSERTED.Id
            VALUES(200,N'Synthetic B',N'B',N'b@example.invalid',N'synthetic-b');
            """);
        var ids = new List<int>();
        foreach (var status in new[] { "open", "waiting-on-operations", "waiting-on-customer", "resolved", "closed", "other" })
            ids.Add(await sql.ExecuteScalarAsync<int>("""
                INSERT dbo.CustomerTickets(ProductId,CustomerId,Subject,Description,Status,LastMessageAt) OUTPUT INSERTED.Id
                VALUES(100,@Customer,N'Synthetic',N'Synthetic',@Status,'2026-10-02');
                """, new { Customer = a, Status = status }));
        await sql.ExecuteAsync("""
            INSERT dbo.CustomerTickets(ProductId,CustomerId,Subject,Description,Status,IsDeleted)
            VALUES(100,@Customer,N'Deleted',N'Synthetic',N'open',1);
            INSERT dbo.CustomerTickets(ProductId,CustomerId,Subject,Description,Status)
            VALUES(200,@Other,N'Other tenant',N'Synthetic',N'open');
            """, new { Customer = a, Other = b });
        await sql.ExecuteAsync("""
            INSERT dbo.CustomerTicketMessages(TicketId,SenderType,SenderName,MessageBody,CreatedAt,IsDeleted)
            VALUES(@Ticket,N'customer',N'Synthetic',N'Visible','2026-10-01',0),
                (@Ticket,N'customer',N'Synthetic',N'Deleted','2026-10-10',1);
            """, new { Ticket = ids[0] });
        var repository = new CustomerTicketingRepository(database.Configuration());
        var report = await repository.GetReportAsync(100);
        var customer = Assert.Single(report.Customers);
        Assert.Equal(a, customer.Id);
        Assert.Equal(6, customer.TotalTicketCount);
        Assert.Equal(4, customer.OpenTicketCount);
        Assert.Equal(new DateTime(2026, 10, 10), customer.LastMessageAt); // Current MAX query includes soft-deleted messages.
        var totals = JsonSerializer.SerializeToElement(report.Totals);
        Assert.Equal(3, totals.GetProperty("OpenTickets").GetInt32());
        Assert.Equal(6, report.Tickets.Count);
        Assert.DoesNotContain(report.Tickets, t => t.Subject == "Other tenant");
        var first = Assert.Single(report.Tickets.Where(t => t.Id == ids[0]));
        Assert.Single(first.Messages);
        Assert.Equal(1, first.MessageCount);
        Assert.Equal(new DateTime(2026, 10, 2), first.LastMessageAt);
        Assert.Null(await repository.GetTicketAsync(
            100,
            await sql.ExecuteScalarAsync<int>("SELECT MAX(Id) FROM dbo.CustomerTickets WHERE ProductId=200")));
    }
}
