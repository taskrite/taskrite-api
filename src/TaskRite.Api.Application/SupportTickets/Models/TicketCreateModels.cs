namespace TaskRite.Api.Application.SupportTickets.Models;

/// <summary>HTTP body for creating a ticket.</summary>
public class CreateTicketDto
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Priority { get; set; } = "medium";
    public int ToDepartment { get; set; }
}

public sealed class CreateSupportTicketRequest
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Priority { get; set; } = "medium";
    public int ToDepartment { get; set; }
    public string? IdempotencyKey { get; set; }
}

public sealed class CreateSupportTicketResult
{
    public int TicketId { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Priority { get; init; } = "medium";
    public int FromDepartmentId { get; init; }
    public int ToDepartmentId { get; init; }
    public TicketActorContext Actor { get; init; } = new();
}
public sealed class DepartmentNotificationTarget
{
    public int DepartmentId { get; init; }
    public string DepartmentName { get; init; } = "";
    public string? Email { get; init; }
}
