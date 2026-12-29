using System.Text.Json.Serialization;
using TaskRite.Api.Application.CustomerTicketing.Attachments;

namespace TaskRite.Api.Application.CustomerTicketing.Models;

public sealed class CustomerTicketCustomerDto
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string CompanyName { get; set; } = "";
    public string ContactName { get; set; } = "";
    public string ContactEmail { get; set; } = "";
    public string? ContactPhone { get; set; }
    public string? Notes { get; set; }
    [JsonIgnore]
    public string? AccessKeyHash { get; set; }
    public bool IsActive { get; set; }
    public int OpenTicketCount { get; set; }
    public int TotalTicketCount { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class CustomerTicketMessageDto
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public string SenderType { get; set; } = "";
    public string SenderName { get; set; } = "";
    public string? SenderEmail { get; set; }
    public string MessageBody { get; set; } = "";
    public bool IsInternal { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<CustomerTicketAttachmentDto> Attachments { get; set; } = new();
}

public sealed class CustomerTicketDetailDto
{
    public int Id { get; set; }
    public string? Reference { get; set; }
    public int CustomerId { get; set; }
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Priority { get; set; } = "medium";
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public int UnreadForOperationsCount { get; set; }
    public int UnreadForCustomerCount { get; set; }
    public int MessageCount { get; set; }
    /// <summary>The change was saved, but the customer could not be e-mailed about it.</summary>
    public bool EmailDeliveryFailed { get; set; }
    public List<CustomerTicketMessageDto> Messages { get; set; } = new();
}

public sealed class CustomerTicketReportDto
{
    public object Totals { get; set; } = new();
    public List<CustomerTicketCustomerDto> Customers { get; set; } = new();
    public List<CustomerTicketDetailDto> Tickets { get; set; } = new();
}

public sealed class CreateCustomerTicketCustomerRequest
{
    public string CompanyName { get; set; } = "";
    public string ContactName { get; set; } = "";
    public string ContactEmail { get; set; } = "";
    public string? ContactPhone { get; set; }
    public string? Notes { get; set; }
}

public sealed class CreatePortalTicketRequest
{
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public string Priority { get; set; } = "medium";
    /// <summary>Keys of files uploaded beforehand (pending) to share with the first message.</summary>
    public List<string>? AttachmentKeys { get; set; }
}

public sealed class CreateTicketMessageRequest
{
    public string MessageBody { get; set; } = "";
    public string? Status { get; set; }
    public List<string>? AttachmentKeys { get; set; }
}

public sealed class UpdateCustomerTicketRequest
{
    public string? Status { get; set; }
    public string? Priority { get; set; }
}

public sealed class CustomerMiniDto
{
    public int id { get; set; }
}

public sealed class AccessKeyResponseDto
{
    public CustomerMiniDto customer { get; set; } = new();
    public string accessKey { get; set; } = "";
}

public sealed class AccessResponseDto
{
    public int customerId { get; set; }
    public string accessKey { get; set; } = "";
}

public sealed class SendCustomerPortalLinkEmailRequest
{
    public string PortalUrl { get; set; } = "";
}

public sealed class SendCustomerPortalLinkEmailResponseDto
{
    public int CustomerId { get; set; }
    public string ContactEmail { get; set; } = "";
    public string PortalUrl { get; set; } = "";
    public DateTime SentAtUtc { get; set; }
}

public sealed class CustomerTicketsResponseDto
{
    public CustomerTicketCustomerDto customer { get; set; } = new();
    public List<CustomerTicketDetailDto> tickets { get; set; } = new();
}
