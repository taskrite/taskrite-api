using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Tasks.Models;

public class CreateSubTaskResponseDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    public int id { get; set; }
    public string message { get; set; } = string.Empty;
}

public class SubTaskResponseDto
{
    public int Id { get; set; }
    public Nullable<int> TaskId { get; set; }
    public string Title { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public string Assignee { get; set; } = string.Empty;
    public int? AssigneeId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class CreateTaskResponseDto
{
    public int id { get; set; }
    public string assignee { get; set; } = string.Empty;
    public string message { get; set; } = string.Empty;
}

public class TaskDetailResponseReturnDto : TaskReadFieldsDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    public int Id { get; set; }
    public long SprintRevision { get; set; }
    public int ProductId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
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

    public List<TaskCommentRawDto> Comments { get; set; } = new();
    public List<TaskAttachmentDto> Attachments { get; set; } = new();
}

public class TaskCommentRawDto
{
    public int Id { get; set; }
    public string? Author { get; set; }
    public int? AuthorId { get; set; }
    public string? AuthorType { get; set; }
    public int? AuthorUserId { get; set; }
    public string? AvatarUrl { get; set; }
    public string? ProfileImageUrl { get; set; }
    public string? Text { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class TaskAttachmentDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Size { get; set; }
    public DateTime? UploadedAt { get; set; }
}

public class TaskDetailResponseDto : TaskReadFieldsDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    public int Id { get; set; }
    public long SprintRevision { get; set; }
    public int ProductId { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public int ProductColumnId { get; set; }
    public string Priority { get; set; } = "";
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
    public List<TaskSprintDto> Sprints { get; set; } = new();
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public int? BoardRank { get; set; }
    public int? BacklogRank { get; set; }
    public List<TaskCommentDto> Comments { get; set; } = new();
    public List<TaskAttachmentDto> Attachments { get; set; } = new();
}

public class TaskSprintDto
{
    public long SprintRevision { get; set; }
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Name { get; set; } = "";
    public string? Goal { get; set; }
    public string? Status { get; set; }
    public bool IsCurrent { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? CapacityPoints { get; set; }
    public string? ReviewNotes { get; set; }
    public string? RetrospectiveNotes { get; set; }
    public DateTime? CreatedAt { get; set; }
}

public class OldTaskSnapshotDto
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public int? ProductColumnId { get; set; }
    public string? ColumnLabel { get; set; }
    public string? NewColumnLabel { get; set; }
    public string Priority { get; set; } = string.Empty;
    public string? Assignee { get; set; }
    public int? AssigneeId { get; set; }
    public int? AssigneePrincipalId { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Tags { get; set; }
    public string? BranchName { get; set; }
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public int? BoardRank { get; set; }
    public int? BacklogRank { get; set; }
}

public class TaskDetailSqlDto : TaskReadFieldsDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    public int Id { get; set; }
    public long SprintRevision { get; set; }
    public int ProductId { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public int ProductColumnId { get; set; }
    public string Priority { get; set; } = "";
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
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public int? BoardRank { get; set; }
    public int? BacklogRank { get; set; }
}

public class TaskCommentDto
{
    public int Id { get; set; }
    public string? Author { get; set; }
    public int? AuthorId { get; set; }
    public string? AuthorType { get; set; }
    public int? AuthorUserId { get; set; }
    public string? AvatarUrl { get; set; }
    public string? ProfileImageUrl { get; set; }
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class TaskListRawDto : TaskReadFieldsDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    public int Id { get; set; }
    public long SprintRevision { get; set; }
    public int ProductId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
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
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public int? BoardRank { get; set; }
    public int? BacklogRank { get; set; }
}

public class SprintDto
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime? EndDate { get; set; }
    public DateTime? CompletionEmailSentAt { get; set; }
}

/// <summary>Fields every task read model has: the board column's status and the planning fields (migration 0070).</summary>
public abstract class TaskReadFieldsDto
{
    /// <summary>Status of the board column the task is in: todo, inprogress, review or done.</summary>
    public string? Status { get; set; }
    /// <summary>The name users see for that column.</summary>
    public string? StatusLabel { get; set; }
    public string TaskType { get; set; } = "task";
    public int? ParentTaskId { get; set; }
    public string? ParentTaskTitle { get; set; }
    public string? AcceptanceCriteria { get; set; }
    public int? OriginalEstimateMinutes { get; set; }
    public int? RemainingEstimateMinutes { get; set; }
    public int OpenBlockerCount { get; set; }

    public void CopyReadFieldsTo(TaskReadFieldsDto target)
    {
        target.Status = Status;
        target.StatusLabel = StatusLabel;
        target.TaskType = TaskType;
        target.ParentTaskId = ParentTaskId;
        target.ParentTaskTitle = ParentTaskTitle;
        target.AcceptanceCriteria = AcceptanceCriteria;
        target.OriginalEstimateMinutes = OriginalEstimateMinutes;
        target.RemainingEstimateMinutes = RemainingEstimateMinutes;
        target.OpenBlockerCount = OpenBlockerCount;
    }
}
