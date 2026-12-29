namespace TaskRite.Api.Application.SupportTickets.Models;

public sealed class SupportTicketUserDepartmentResult
{
    public int? DepartmentId { get; set; }
    public string? Department { get; set; }
    /// <summary>The member role inside the department ("manager" or "member").</summary>
    public string? Role { get; set; }
    public bool Found { get; set; }
}

