using System.Text.Json.Serialization;
namespace TaskRite.Api.Application.Tasks.Models;

public sealed class TaskSummaryDto : TaskReadFieldsDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    public int Id { get; set; }
    public long SprintRevision { get; set; }
    public int ProductId { get; set; }
    public string? Title { get; set; }
    public int? ProductColumnId { get; set; }
    public string? Priority { get; set; }

    public string? Assignee { get; set; }
    public int? AssigneeId { get; set; }

    public int? AssigneePrincipalId { get; set; }
    public string? AssigneeType { get; set; }
    public int? AssigneeUserId { get; set; }
    public string? AssigneeAvatarUrl { get; set; }
    public string? AssigneeProfileImageUrl { get; set; }

    public DateTime? DueDate { get; set; }
    public string? Tags { get; set; }
    public string? BranchName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public int? SprintId { get; set; }
    public string? SprintName { get; set; }
    public List<int> SprintIds { get; set; } = new();
    public List<TaskSprintView> Sprints { get; set; } = new();
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public int? BoardRank { get; set; }
    public int? BacklogRank { get; set; }

    public string DescriptionPreview { get; set; } = "";
    public int CommentCount { get; set; }
    public int AttachmentCount { get; set; }
    public int SubtaskCount { get; set; }
    public int CompletedSubtaskCount { get; set; }
}
