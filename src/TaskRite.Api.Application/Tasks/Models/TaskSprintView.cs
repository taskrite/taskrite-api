namespace TaskRite.Api.Application.Tasks.Models;

public sealed class TaskSprintView
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsCurrent { get; set; }
    /// <summary>When the task joined this sprint (UTC); null for rows written before the column existed.</summary>
    public DateTime? AddedAt { get; set; }
}

