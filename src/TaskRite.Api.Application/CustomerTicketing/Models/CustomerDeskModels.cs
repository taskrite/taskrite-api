using TaskRite.Api.Application.CustomerTicketing.Attachments;

namespace TaskRite.Api.Application.CustomerTicketing.Models;

public sealed class CustomerDeskTicketQuery
{
    public string? View { get; set; }
    public string? Status { get; set; }
    public string? Priority { get; set; }
    public int? CustomerId { get; set; }
    public int? AssignedUserId { get; set; }
    public string? Search { get; set; }
    public string? Sort { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public sealed class CustomerDeskTicketListItemDto
{
    public int Id { get; set; }
    public string? Reference { get; set; }
    public int CustomerId { get; set; }
    public string CompanyName { get; set; } = "";
    public string ContactName { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Preview { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Priority { get; set; } = "medium";
    public int? AssignedUserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public string? LastSenderType { get; set; }
    public int UnreadForOperationsCount { get; set; }
    public int MessageCount { get; set; }
}

public sealed class CustomerDeskTicketPageDto
{
    public List<CustomerDeskTicketListItemDto> Items { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}

public sealed class CustomerDeskSummaryDto
{
    public int Open { get; set; }
    public int All { get; set; }
    public int Mine { get; set; }
    public int Unassigned { get; set; }
    public int NeedsReply { get; set; }
    public int WaitingOnCustomer { get; set; }
    public int Resolved { get; set; }
    public int Unread { get; set; }
    public int CriticalOpen { get; set; }
    public int Customers { get; set; }
    public int ActiveCustomers { get; set; }
}

public sealed class CustomerDeskMessageDto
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

public sealed class CustomerDeskTicketDetailDto
{
    public int Id { get; set; }
    public string? Reference { get; set; }
    public int CustomerId { get; set; }
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Priority { get; set; } = "medium";
    public int? AssignedUserId { get; set; }
    public DateTime? AssignedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public int UnreadForOperationsCount { get; set; }
    public int UnreadForCustomerCount { get; set; }
    public CustomerTicketCustomerDto? Customer { get; set; }
    public List<CustomerDeskMessageDto> Messages { get; set; } = new();
}

public sealed class CustomerDeskCustomerQuery
{
    public string? Search { get; set; }
    public bool IncludeInactive { get; set; } = true;
}

public sealed class UpdateCustomerTicketCustomerRequest
{
    public string CompanyName { get; set; } = "";
    public string ContactName { get; set; } = "";
    public string ContactEmail { get; set; } = "";
    public string? ContactPhone { get; set; }
    public string? Notes { get; set; }
}

public sealed class SetCustomerTicketCustomerStatusRequest
{
    public bool IsActive { get; set; }
}

public sealed class AssignCustomerTicketRequest
{
    public int? AssignedUserId { get; set; }
}

public sealed class CreateInternalNoteRequest
{
    public string MessageBody { get; set; } = "";
    public List<string>? AttachmentKeys { get; set; }
}

public sealed class CustomerTicketSettingsDto
{
    public string TicketPrefix { get; set; } = CustomerTicketReference.DefaultPrefix;
    public string SampleReference { get; set; } = "";
    public bool IsConfigurable { get; set; }
}

public sealed class UpdateCustomerTicketSettingsRequest
{
    public string TicketPrefix { get; set; } = "";
}
