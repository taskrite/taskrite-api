using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Body of the TaskUpdated realtime event sent after a full update, also returned to the caller when task concurrency
/// is on. A full update stores every field, so an empty one was cleared: the event carries the stored value, never the
/// previous one.
/// </summary>
internal static class TaskUpdatedEvent
{
    public static object Build(
        int taskId, int productId, UpdateTaskRequest request, TaskAssignee assignee, List<int> sprintIds, long sprintRevision, string? revision) => new
        {
            Id = taskId,
            ProductId = productId,
            Title = request.Title,
            Description = request.Description ?? "",
            ProductColumnId = request.ProductColumnId,
            Priority = request.Priority ?? TaskFieldChanges.DefaultPriority,
            Assignee = assignee.DisplayName,
            AssigneeId = assignee.LegacyUserId,
            AssigneePrincipalId = assignee.PrincipalId,
            AssigneeType = assignee.Principal?.PrincipalType,
            AssigneeUserId = assignee.Principal?.UserId,
            DueDate = request.DueDate,
            Tags = TaskFieldChanges.SerializeTags(request.Tags),
            CreatedAt = (object?)null,
            UpdatedAt = DateTime.UtcNow.ToString("o"),
            StoryPoints = request.StoryPoints,
            BacklogOrder = request.BacklogOrder,
            BranchName = TaskFieldChanges.NormalizeBranch(request.BranchName),
            SprintIds = sprintIds,
            SprintRevision = sprintRevision,
            Revision = revision,
            Sprints = sprintIds.Select(s => new { Id = s }).ToList(),
            Comments = new List<object>(),
            Attachments = new List<object>()
        };
}
