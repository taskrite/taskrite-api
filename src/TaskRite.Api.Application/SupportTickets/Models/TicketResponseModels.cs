namespace TaskRite.Api.Application.SupportTickets.Models;

/// <summary>HTTP body for replying to a ticket.</summary>
public class AddResponseDto
{
    public string Content { get; set; } = string.Empty;
}

public sealed class AddTicketResponseRequest
{
    public string? Content { get; set; }
    public string? IdempotencyKey { get; set; }
}

public enum TicketReplyWriteStatus { Created, Replayed, Conflict, Forbidden, NotFound }
public sealed record TicketReplyWrite(TicketReplyWriteStatus Status, int ResponseId = 0);

public sealed class AddTicketResponseResult
{
    public int ResponseId { get; init; }
    public string Content { get; init; } = "";
}

public sealed class TicketActorContext
{
    public string ActorName { get; init; } = "Unknown";
    public int? DepartmentId { get; init; }
    public string? DepartmentName { get; init; }
}

