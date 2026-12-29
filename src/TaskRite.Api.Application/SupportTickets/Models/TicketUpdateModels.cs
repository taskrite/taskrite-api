using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.SupportTickets.Models;

/// <summary>HTTP body for updating a ticket. Omitted fields keep their current value.</summary>
public class UpdateTicketDto
{
    private int? _assignedTo;

    public string? Status { get; set; }

    /// <summary>An explicit null unassigns the ticket; leaving the field out keeps the assignee.</summary>
    public int? AssignedTo
    {
        get => _assignedTo;
        set
        {
            _assignedTo = value;
            AssignedToSpecified = true;
        }
    }

    [JsonIgnore]
    public bool AssignedToSpecified { get; private set; }

    public string? Priority { get; set; }
}

public sealed class UpdateSupportTicketRequest
{
    public string? Status { get; set; }
    public int? AssignedTo { get; set; }
    public bool AssignedToSpecified { get; set; } = true;
    public string? Priority { get; set; }
}

public sealed class SupportTicketUpdateState
{
    public string? OldStatus { get; set; }
    public int? OldAssigned { get; set; }
    public string? OldPriority { get; set; }
    public int? ToDepartmentId { get; set; }
}

/// <summary>Which fields an update request really changes compared with the stored ticket.</summary>
public sealed record SupportTicketUpdateChanges(bool Status, bool Priority, bool Assignment)
{
    public static SupportTicketUpdateChanges Between(UpdateSupportTicketRequest request, SupportTicketUpdateState state) => new(
        Status: request.Status != null && !string.Equals(request.Status, state.OldStatus, StringComparison.OrdinalIgnoreCase),
        Priority: request.Priority != null && !string.Equals(request.Priority, state.OldPriority, StringComparison.OrdinalIgnoreCase),
        Assignment: request.AssignedTo != state.OldAssigned);
}

public sealed class SupportTicketUpdateResult
{
    public string NewStatus { get; init; } = "open";
    public string NewPriority { get; init; } = "medium";
    public int? NewAssigned { get; init; }
    public string? OldStatus { get; init; }
    public string? OldPriority { get; init; }
    public int? OldAssigned { get; init; }
    public TicketActorContext Actor { get; init; } = new();
    public bool StatusChanged { get; init; }
    public bool PriorityChanged { get; init; }
    public bool AssignmentChanged { get; init; }
}

