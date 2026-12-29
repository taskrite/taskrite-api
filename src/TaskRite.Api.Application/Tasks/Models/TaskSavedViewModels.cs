namespace TaskRite.Api.Application.Tasks.Models;

public sealed class CreateTaskSavedViewRequest
{
    public int ProductId { get; set; }
    /// <summary>"board" or "backlog".</summary>
    public string Scope { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>The filter part of the page URL; unknown keys are dropped by the API.</summary>
    public string? Query { get; set; }
    public bool IsShared { get; set; }
}

public sealed class TaskSavedViewDto
{
    public int Id { get; set; }
    public string Scope { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Query { get; set; } = string.Empty;
    public bool IsShared { get; set; }
    public bool IsMine { get; set; }
    public string OwnerName { get; set; } = string.Empty;
}

/// <summary>Available is false until migration 0073 has run; the client then hides the views menu.</summary>
public sealed class TaskSavedViewListDto
{
    public bool Available { get; set; }
    public List<TaskSavedViewDto> Views { get; set; } = new();
}
