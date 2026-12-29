using System.Text.Json.Serialization;
namespace TaskRite.Api.Application.Tasks.Models;

public sealed class TaskPagedResult<T>
{
    public List<T> Items { get; set; } = new();
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalCount { get; set; }
    public int TotalPages { get; set; }
}

public sealed class TaskHistoryDto
{
    public int? Id { get; set; }
    public int TaskId { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public string FieldChanged { get; set; } = string.Empty;
    public string OldValue { get; set; } = string.Empty;
    public string NewValue { get; set; } = string.Empty;
    public int? ActorUserId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string ActorDepartment { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

/// <summary>The task as it stands once its branch is linked.</summary>
public sealed class LinkedBranchTaskDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Status { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? CreatedAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? UpdatedAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SprintRevision { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? SprintIds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Priority { get; set; }
    public string? Assignee { get; set; }
    public int? AssigneeId { get; set; }
    public int? AssigneePrincipalId { get; set; }
    public string? DueDate { get; set; }
    public string? Tags { get; set; }
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public string? BranchName { get; set; }
    public string? BranchStartSha { get; set; }
    public int? ProductColumnId { get; set; }
}

public sealed class CreateTaskBranchResponseDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? OperationId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OperationState { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RemoteOutcomeKnown { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Task { get; set; }
    public int TaskId { get; set; }
    public string? BranchName { get; set; }
    public string? BranchStartSha { get; set; }
    public bool RemoteBranchCreated { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? GitLabProjectName { get; set; }
    public int? GitLabConfigId { get; set; }
}

