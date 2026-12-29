using System.Text.Json;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>One changed field as recorded in the task history.</summary>
internal sealed record TaskFieldChange(string Field, string? OldValue, string? NewValue, string? Notes = null);

/// <summary>Works out which fields a full task update changes. Sprint membership is compared separately.</summary>
internal static class TaskFieldChanges
{
    /// <summary>Stored when the client sends no priority.</summary>
    public const string DefaultPriority = "medium";

    public static IReadOnlyList<TaskFieldChange> Between(OldTaskSnapshotDto current, UpdateTaskRequest request)
    {
        var changes = new List<TaskFieldChange>();
        void AddIfChanged(string field, string? oldValue, string? newValue)
        {
            if (oldValue != newValue)
            {
                changes.Add(new TaskFieldChange(field, oldValue, newValue));
            }
        }

        AddIfChanged("Title", current.Title, request.Title);
        AddIfChanged("Description", current.Description, request.Description ?? "");

        // Compared by id: two columns may carry the same label.
        if (current.ProductColumnId != request.ProductColumnId)
        {
            changes.Add(new TaskFieldChange("ProductColumn", current.ColumnLabel, current.NewColumnLabel));
        }

        AddIfChanged("Priority", current.Priority, request.Priority ?? DefaultPriority);
        AddIfChanged("Assignee", current.Assignee, request.Assignee);
        AddIfChanged("DueDate", current.DueDate?.ToString("yyyy-MM-dd"), request.DueDate);
        AddIfChanged("Tags", current.Tags, SerializeTags(request.Tags));
        AddIfChanged("StoryPoints", current.StoryPoints?.ToString(), request.StoryPoints?.ToString());
        AddIfChanged("BacklogOrder", current.BacklogOrder?.ToString(), request.BacklogOrder?.ToString());

        // Surrounding blanks do not count as a change, but the stored value is recorded as it was.
        var requestedBranch = NormalizeBranch(request.BranchName);
        if (NormalizeBranch(current.BranchName) != requestedBranch)
        {
            changes.Add(new TaskFieldChange("BranchName", current.BranchName, requestedBranch));
        }

        return changes;
    }

    public static string? NormalizeBranch(string? branchName) =>
        string.IsNullOrWhiteSpace(branchName) ? null : branchName.Trim();

    public static string? SerializeTags(string[]? tags) =>
        tags != null ? JsonSerializer.Serialize(tags) : null;
}
