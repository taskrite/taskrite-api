namespace TaskRite.Api.Application.SupportTickets.Models;

public sealed class SupportTicketChatItem
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "";
    public string Priority { get; set; } = "";
    public int FromDepartmentId { get; set; }
    public int ToDepartmentId { get; set; }
    public string FromDepartment { get; set; } = "";
    public string ToDepartment { get; set; } = "";
    public string CreatedBy { get; set; } = "Unknown";
    public string AssignedTo { get; set; } = "Unassigned";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class SendSupportTicketMessageRequest
{
    public int GroupId { get; set; }
    public int TicketId { get; set; }
    public int ProductId { get; set; }
}

