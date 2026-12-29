namespace TaskRite.Api.Application.Tasks.Models;

public static class TaskOrderScopes
{
    public const string Board = "board";
    public const string Backlog = "backlog";

    public static string? Normalize(string? scope) => scope?.Trim().ToLowerInvariant() switch
    {
        Board => Board,
        Backlog => Backlog,
        _ => null
    };
}

public sealed class ReorderTasksRequest
{
    public int ProductId { get; set; }
    /// <summary>"board" (order inside a board column) or "backlog" (order inside a planner section).</summary>
    public string Scope { get; set; } = string.Empty;
    /// <summary>The visible list in its new order. Ranks become Offset + index + 1.</summary>
    public List<int> TaskIds { get; set; } = new();
    /// <summary>Position of the first id inside the whole list (paged backlog sections).</summary>
    public int Offset { get; set; }
    /// <summary>The task the user dragged. Members without product-wide edit rights may only reorder by moving a task they can edit.</summary>
    public int? MovedTaskId { get; set; }
}

public sealed class TaskOrderRankDto
{
    public int TaskId { get; set; }
    public int Rank { get; set; }
}

public sealed class TaskOrderChangedDto
{
    public int ProductId { get; set; }
    public string Scope { get; set; } = string.Empty;
    public List<TaskOrderRankDto> Ranks { get; set; } = new();
}
