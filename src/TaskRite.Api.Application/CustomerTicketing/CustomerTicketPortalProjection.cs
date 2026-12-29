using System.Globalization;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>
/// Customer-facing portal contract. Database ids (ticket, message, customer, product) are sequential and would
/// reveal a company's volume to its customers, so the portal only ever sees the opaque ticket reference.
/// </summary>
public sealed class PortalCustomerDto
{
    public string CompanyName { get; set; } = "";
    public string ContactName { get; set; } = "";
    public string ContactEmail { get; set; } = "";
}

public sealed class PortalMessageDto
{
    /// <summary>Position within the ticket's public conversation; stable because messages are append-only.</summary>
    public string Key { get; set; } = "";
    public string SenderType { get; set; } = "";
    public string SenderName { get; set; } = "";
    public string MessageBody { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public List<PortalAttachmentDto> Attachments { get; set; } = new();
}

/// <summary>A shared file as the customer sees it: download key, name and size only.</summary>
public sealed class PortalAttachmentDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string MimeType { get; set; } = "";
    public long Size { get; set; }
    public string UploadedByType { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class PortalTicketDto
{
    /// <summary>Route key for portal requests: the compact reference code (legacy databases fall back to the id).</summary>
    public string Key { get; set; } = "";
    public string? Reference { get; set; }
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Priority { get; set; } = "medium";
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public int MessageCount { get; set; }
    public List<PortalMessageDto> Messages { get; set; } = new();
}

public sealed class PortalSessionDto
{
    public PortalCustomerDto Customer { get; set; } = new();
    public List<PortalTicketDto> Tickets { get; set; } = new();
}

public static class CustomerTicketPortalProjection
{
    public static PortalSessionDto ToPortalSession(CustomerTicketsResponseDto session) => new()
    {
        Customer = new PortalCustomerDto
        {
            CompanyName = session.customer.CompanyName,
            ContactName = session.customer.ContactName,
            ContactEmail = session.customer.ContactEmail
        },
        Tickets = session.tickets.Select(ToPortalTicket).ToList()
    };

    public static PortalTicketDto ToPortalTicket(CustomerTicketDetailDto ticket)
    {
        // Session reads carry only the latest messages; keys stay the message's position in the whole public
        // conversation so a windowed and a full read of the same ticket agree.
        var offset = Math.Max(0, ticket.MessageCount - ticket.Messages.Count);
        return ProjectTicket(ticket, offset);
    }

    private static PortalTicketDto ProjectTicket(CustomerTicketDetailDto ticket, int offset) => new()
    {
        Key = KeyOf(ticket),
        Reference = string.IsNullOrWhiteSpace(ticket.Reference) ? null : ticket.Reference,
        Subject = ticket.Subject,
        Description = ticket.Description,
        Status = ticket.Status,
        Priority = ticket.Priority,
        CreatedAt = ticket.CreatedAt,
        UpdatedAt = ticket.UpdatedAt,
        LastMessageAt = ticket.LastMessageAt,
        MessageCount = ticket.MessageCount,
        Messages = ticket.Messages.Select((message, index) => new PortalMessageDto
        {
            Key = (offset + index + 1).ToString(CultureInfo.InvariantCulture),
            SenderType = message.SenderType,
            SenderName = message.SenderName,
            MessageBody = message.MessageBody,
            CreatedAt = message.CreatedAt,
            // Defence in depth: the repository already excludes internal files from portal reads.
            Attachments = message.Attachments.Where(file => !file.IsInternal).Select(file => new PortalAttachmentDto
            {
                Key = file.Key,
                Name = file.Name,
                MimeType = file.MimeType,
                Size = file.Size,
                UploadedByType = file.UploadedByType,
                CreatedAt = file.CreatedAt
            }).ToList()
        }).ToList()
    };

    /// <summary>The compact code ("7KQ2M9XD") when available; otherwise the legacy numeric id.</summary>
    public static string KeyOf(CustomerTicketDetailDto ticket)
    {
        var code = CustomerTicketReference.TryExtractCode(ticket.Reference);
        return code ?? ticket.Id.ToString(CultureInfo.InvariantCulture);
    }
}
