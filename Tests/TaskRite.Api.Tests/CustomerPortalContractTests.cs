using System.Text.Json;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Infrastructure.CustomerTicketing;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>
/// SEC-001: the external portal receives an explicit allowlist. Internal customer fields written by the operations
/// team (notes, phone, counters, ids, access key hash) must never appear in a portal JSON response.
/// </summary>
public sealed class CustomerPortalContractTests
{
    private const string InternalNote = "SYNTHETIC-internal-operations-note";

    [Fact]
    public void Portal_session_serialises_only_the_allowlisted_customer_fields()
    {
        var session = new CustomerTicketsResponseDto
        {
            customer = new CustomerTicketCustomerDto
            {
                Id = 41,
                ProductId = 7,
                CompanyName = "Synthetic Co",
                ContactName = "Ada",
                ContactEmail = "ada@fixture.invalid",
                ContactPhone = "+900000000000",
                Notes = InternalNote,
                AccessKeyHash = "SYNTHETIC-hash",
                IsActive = true,
                OpenTicketCount = 3,
                TotalTicketCount = 9
            },
            tickets = new List<CustomerTicketDetailDto>()
        };

        var json = JsonSerializer.Serialize(CustomerTicketPortalProjection.ToPortalSession(session),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var document = JsonDocument.Parse(json);
        var customer = document.RootElement.GetProperty("customer");

        Assert.Equal(new[] { "companyName", "contactEmail", "contactName" },
            customer.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(InternalNote, json);
        Assert.DoesNotContain("SYNTHETIC-hash", json);
        Assert.DoesNotContain("+900000000000", json);
    }

    [Fact]
    public void Portal_customer_contract_type_has_no_internal_fields()
    {
        var names = typeof(PortalCustomerDto).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(new[] { "CompanyName", "ContactEmail", "ContactName" }, names);
    }

    [Fact]
    public void Windowed_ticket_keeps_message_keys_as_positions_in_the_whole_conversation()
    {
        var ticket = new CustomerTicketDetailDto
        {
            Id = 5,
            Subject = "s",
            Description = "d",
            MessageCount = 40,
            Messages = Enumerable.Range(0, 30).Select(i => new CustomerTicketMessageDto { Id = 100 + i, TicketId = 5, SenderType = "customer", MessageBody = $"m{i}" }).ToList()
        };
        var projected = CustomerTicketPortalProjection.ToPortalTicket(ticket);
        Assert.Equal("11", projected.Messages.First().Key);
        Assert.Equal("40", projected.Messages.Last().Key);

        ticket.MessageCount = 30;
        Assert.Equal("1", CustomerTicketPortalProjection.ToPortalTicket(ticket).Messages.First().Key);
    }

    [Fact]
    public void Newest_first_sorts_the_whole_projection_and_leaves_it_unchanged()
    {
        var sorted = CustomerTicketingSql.NewestFirst(CustomerTicketingSql.PortalTicketProjection);
        Assert.StartsWith("SELECT x.* FROM (" + CustomerTicketingSql.PortalTicketProjection + ") x ORDER BY ", sorted);
        Assert.EndsWith("x.LastMessageAt DESC, x.CreatedAt DESC, x.Id DESC", sorted);
    }
}
