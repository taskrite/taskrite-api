using System.Data.Common;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Body of the TaskUpdated realtime event sent after a column or assignee change.</summary>
internal static class TaskFieldUpdatedEvent
{
    public static async Task<object> BuildAsync(
        DbConnection connection,
        TaskFieldSnapshot task)
    {
        var taskSprintItems = await TaskSprintLookup.GetTaskSprintsAsync(connection, task.ProductId, task.Id);
        var selectedSprint = TaskSprintLookup.SelectDisplayed(taskSprintItems);

        return new
        {
            Id = task.Id,
            Revision = task.Revision,
            SprintRevision = task.SprintRevision,
            ProductId = task.ProductId,
            Title = task.Title,
            Description = task.Description,
            ProductColumnId = task.ProductColumnId,
            Priority = task.Priority,
            Assignee = task.Assignee,
            AssigneeId = task.AssigneeUserId,
            AssigneePrincipalId = task.AssigneePrincipalId,
            AssigneeType = task.AssigneeType,
            AssigneeUserId = task.AssigneeUserId,
            AssigneeAvatarUrl = task.AssigneeAvatarUrl,
            AssigneeProfileImageUrl = task.AssigneeProfileImageUrl,
            DueDate = task.DueDate,
            Tags = task.Tags,
            CreatedAt = (object?)null,
            UpdatedAt = DateTime.UtcNow.ToString("o"),
            SprintId = selectedSprint?.Id,
            SprintName = selectedSprint?.Name,
            SprintIds = taskSprintItems.Select(x => x.Id).ToList(),
            Sprints = taskSprintItems,
            StoryPoints = task.StoryPoints,
            BacklogOrder = task.BacklogOrder,
            BranchName = task.BranchName,
            Comments = new List<object>(),
            Attachments = new List<object>()
        };
    }
}
