namespace TaskRite.Api.Application.Tasks.Models;

public sealed class CreateTaskRequest
{
    public int ProductId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int? ProductColumnId { get; set; }
    public string Priority { get; set; } = string.Empty;
    public string Assignee { get; set; } = string.Empty;
    public int? AssigneePrincipalId { get; set; }
    public int? AssigneeId { get; set; }
    public string? DueDate { get; set; }
    public string[] Tags { get; set; } = Array.Empty<string>();
    public List<int>? SprintIds { get; set; }
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public string? TaskType { get; set; }
    public int? ParentTaskId { get; set; }
    public string? AcceptanceCriteria { get; set; }
}

public sealed class UpdateTaskRequest
{
    public string? ExpectedRevision { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int? ProductColumnId { get; set; }
    public string Priority { get; set; } = string.Empty;
    public string Assignee { get; set; } = string.Empty;
    public int? AssigneePrincipalId { get; set; }
    public int? AssigneeId { get; set; }
    public string? DueDate { get; set; }
    public string[] Tags { get; set; } = Array.Empty<string>();
    public List<int>? SprintIds { get; set; }
    public long? ExpectedSprintRevision { get; set; }
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public string? BranchName { get; set; }
}

/// <summary>Replaces the planning fields of a task as a set (migration 0070).</summary>
public sealed class UpdateTaskPlanningRequest
{
    public string? ExpectedRevision { get; set; }
    public string? TaskType { get; set; }
    public int? ParentTaskId { get; set; }
    public string? AcceptanceCriteria { get; set; }
    public int? OriginalEstimateMinutes { get; set; }
    public int? RemainingEstimateMinutes { get; set; }
}

public sealed class AddTaskDependencyRequest
{
    public int BlockingTaskId { get; set; }
}

public sealed class AddTaskRelationRequest
{
    public int RelatedTaskId { get; set; }
}

public sealed class UpdateColumnWipLimitRequest
{
    public int? WipLimit { get; set; }
}

public sealed class UpdateSprintNotesRequest
{
    public string? ReviewNotes { get; set; }
    public string? RetrospectiveNotes { get; set; }
}

public sealed class TaskDependencyItemDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string TaskType { get; set; } = "task";
    public string? ColumnStatus { get; set; }
    public string? ColumnLabel { get; set; }
    public bool IsDone { get; set; }
}

public sealed class TaskWatcherDto
{
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>Who follows a task, and whether the caller does.</summary>
public sealed class TaskWatchersDto
{
    /// <summary>False until migration 0072 has run; the client then hides the watch button.</summary>
    public bool Available { get; set; }
    public bool IsWatching { get; set; }
    public List<TaskWatcherDto> Watchers { get; set; } = new();
}

public sealed class TaskDependenciesDto
{
    public List<TaskDependencyItemDto> BlockedBy { get; set; } = new();
    public List<TaskDependencyItemDto> Blocks { get; set; } = new();
    /// <summary>"Relates to" links (migration 0071); empty until the table exists.</summary>
    public List<TaskDependencyItemDto> RelatesTo { get; set; } = new();
}

public sealed class CreateSprintRequest
{
    public int ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Goal { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? DurationWeeks { get; set; }
    public int? CapacityPoints { get; set; }
}

public sealed class CompleteSprintRequest
{
    public string UnfinishedDisposition { get; set; } = "keep";
    public int? TargetSprintId { get; set; }
    public long? ExpectedSprintRevision { get; set; }
    public string? IdempotencyKey { get; set; }
    public List<SprintTaskRevision>? ExpectedTaskRevisions { get; set; }
    public bool SendReportEmail { get; set; } = true;
}

public sealed class UpdateTaskSprintRequest
{
    public string? ExpectedRevision { get; set; }
    public int? SprintId { get; set; }
    public long? ExpectedSprintRevision { get; set; }
}

public sealed class UpdateTaskSprintsRequest
{
    public string? ExpectedRevision { get; set; }
    public List<int>? SprintIds { get; set; }
    public long? ExpectedSprintRevision { get; set; }
}

public sealed class UpdateTaskColumnRequest
{
    public string? ExpectedRevision { get; set; }
    public int? ProductColumnId { get; set; }
}

public sealed class UpdateTaskAssigneeRequest
{
    public string? ExpectedRevision { get; set; }
    public string? Assignee { get; set; }
    public int? AssigneePrincipalId { get; set; }
    public int? AssigneeId { get; set; }
}

public sealed class AddCommentRequest
{
    public string Author { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}

public sealed class AddAttachmentRequest
{
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Size { get; set; } = string.Empty;
}

public sealed class SaveTaskNoteRequest
{
    public string? Note { get; set; }
}

public sealed class AddSubTaskRequest
{
    public string Title { get; set; } = string.Empty;
    public string Assignee { get; set; } = "";
    public int? AssigneeId { get; set; }
}

public sealed class UpdateSubTaskRequest
{
    public string Title { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public string Assignee { get; set; } = "";
    public int? AssigneeId { get; set; }
}

public sealed class CreateTaskBranchRequest
{
    public string? ExpectedRevision { get; set; }
    public int TaskId { get; set; }
    public string? BranchName { get; set; }
    public int? GitLabConfigId { get; set; }
    public string? GitLabProjectId { get; set; }
}

