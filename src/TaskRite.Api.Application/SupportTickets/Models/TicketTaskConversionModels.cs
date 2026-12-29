namespace TaskRite.Api.Application.SupportTickets.Models;

public sealed class ConvertTicketToTaskDto
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public int? ProductColumnId { get; set; }
    public string? Priority { get; set; }
    public string? Assignee { get; set; }
    public int? AssigneeId { get; set; }
    public int? AssigneePrincipalId { get; set; }
    public string? DueDate { get; set; }
    public string[]? Tags { get; set; }
    public int? StoryPoints { get; set; }
    /// <summary>Optional sprint of the same product the new task is added to.</summary>
    public int? SprintId { get; set; }
}

public sealed class LinkedTaskDto
{
    public string? Status { get; set; }
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? Priority { get; set; }
    public string? Assignee { get; set; }
    public int? ProductColumnId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class TicketTaskConversionResult
{
    public int TaskId { get; init; }
    public string Title { get; init; } = "";
    public IReadOnlyCollection<LinkedTaskDto> LinkedTasks { get; init; } = Array.Empty<LinkedTaskDto>();
}

public sealed class SupportTicketForTaskConversion
{
    public long Id { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Status { get; set; }
    public string? Priority { get; set; }
    public int? From_Department { get; set; }
    public int? To_Department { get; set; }
    public int? Created_By { get; set; }
    public int? Assigned_To { get; set; }
}

