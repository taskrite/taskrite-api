using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Adds sprints, comments and attachments to task rows. Each kind is loaded with one query for the whole list.
/// The caller has already checked that the user may read these tasks.
/// </summary>
internal static class TaskListItemComposer
{
    public static async Task<List<TaskDetailResponseReturnDto>> ComposeAsync(
        DbConnection connection,
        IReadOnlyList<TaskListRawDto> tasks,
        int? currentSprintId)
    {
        var taskIds = tasks.Select(t => t.Id).ToList();
        var sprintLookup = await LoadSprintLookupAsync(connection, taskIds, currentSprintId);
        var commentsLookup = await LoadCommentsLookupAsync(connection, taskIds);
        var attachmentsLookup = await LoadAttachmentsLookupAsync(connection, taskIds);

        return tasks.Select(task =>
        {
            var taskSprintItems = sprintLookup.TryGetValue(task.Id, out var sprints)
                ? sprints
                : new List<TaskSprintView>();

            var selectedSprint = TaskSprintLookup.SelectDisplayed(taskSprintItems);

            var item = new TaskDetailResponseReturnDto
            {
                Id = task.Id,
                ProductId = task.ProductId,
                Title = task.Title,
                Description = task.Description,
                ProductColumnId = task.ProductColumnId,
                Priority = task.Priority,
                Assignee = task.Assignee,
                AssigneePrincipalId = task.AssigneePrincipalId,
                AssigneeId = task.AssigneeUserId,
                AssigneeType = task.AssigneeType,
                AssigneeUserId = task.AssigneeUserId,
                AssigneeAvatarUrl = task.AssigneeAvatarUrl,
                AssigneeProfileImageUrl = task.AssigneeProfileImageUrl,
                DueDate = task.DueDate,
                Tags = task.Tags,
                CreatedAt = task.CreatedAt,
                UpdatedAt = task.UpdatedAt,
                SprintId = selectedSprint?.Id,
                SprintName = selectedSprint?.Name,
                SprintIds = taskSprintItems.Select(x => x.Id).ToList(),
                Sprints = taskSprintItems,
                StoryPoints = task.StoryPoints,
                BacklogOrder = task.BacklogOrder,
                BoardRank = task.BoardRank,
                BacklogRank = task.BacklogRank,
                SprintRevision = task.SprintRevision,
                Revision = task.Revision,
                BranchName = task.BranchName,
                Comments = commentsLookup.TryGetValue(task.Id, out var comments)
                    ? comments
                    : new List<TaskCommentRawDto>(),
                Attachments = attachmentsLookup.TryGetValue(task.Id, out var attachments)
                    ? attachments
                    : new List<TaskAttachmentDto>()
            };
            task.CopyReadFieldsTo(item);
            return item;
        }).ToList();
    }

    internal static async Task<Dictionary<int, List<TaskSprintView>>> LoadSprintLookupAsync(
        DbConnection connection,
        IReadOnlyList<int> taskIds,
        int? currentSprintId,
        CancellationToken cancellationToken = default,
        int? productId = null)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<int, List<TaskSprintView>>();
        }

        var parameters = new DynamicParameters();
        parameters.Add("TaskIds", taskIds);
        parameters.Add("CurrentSprintId", currentSprintId);
        parameters.Add("ScopeProductId", productId);

        var assignments = await connection.QueryAsync<TaskSprintMembershipRow>(new CommandDefinition(@"
            SELECT
                tsa.TaskId,
                tsa.SprintId,
                ts.Name AS SprintName,
                tsa.AddedAt,
                CASE WHEN ts.Id = @CurrentSprintId THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS IsCurrent
            FROM TaskSprintAssignments tsa
            INNER JOIN TaskSprints ts
                ON ts.Id = tsa.SprintId
               AND ts.IsDeleted = 0
            WHERE tsa.TaskId IN @TaskIds
              AND tsa.IsDeleted = 0 AND (CAST(@ScopeProductId AS int) IS NULL OR ts.ProductId=@ScopeProductId)",
            parameters, cancellationToken: cancellationToken));

        return TaskLookupProjection.Build(assignments, static row => row.TaskId, static row => row.ToView());
    }

    private static async Task<Dictionary<int, List<TaskCommentRawDto>>> LoadCommentsLookupAsync(
        DbConnection connection,
        IReadOnlyList<int> taskIds)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<int, List<TaskCommentRawDto>>();
        }

        var comments = await connection.QueryAsync<TaskCommentLookupDto>(@"
            SELECT
                tc.TaskId,
                " + TaskSqlFragments.CommentColumns + @"
            FROM TaskComments tc
            LEFT JOIN Principals p
                ON p.ID = tc.Principal_ID
            LEFT JOIN dbo.User_Profiles up
                ON up.User_ID = p.User_ID
            WHERE tc.TaskId IN @TaskIds
              AND (tc.IsDeleted = 0 OR tc.IsDeleted IS NULL)",
            new { TaskIds = taskIds });

        return TaskLookupProjection.Build(comments, static comment => comment.TaskId,
            static comment => (TaskCommentRawDto)comment);
    }

    private static async Task<Dictionary<int, List<TaskAttachmentDto>>> LoadAttachmentsLookupAsync(
        DbConnection connection,
        IReadOnlyList<int> taskIds)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<int, List<TaskAttachmentDto>>();
        }

        var attachments = await connection.QueryAsync<TaskAttachmentLookupDto>(@"
            SELECT Id, TaskId, Name, Url, Size, UploadedAt
            FROM TaskAttachments
            WHERE TaskId IN @TaskIds",
            new { TaskIds = taskIds });

        return TaskLookupProjection.Build(attachments, static attachment => attachment.TaskId,
            static attachment => (TaskAttachmentDto)attachment);
    }

    private sealed class TaskCommentLookupDto : TaskCommentRawDto
    {
        public int TaskId { get; set; }
    }

    private sealed class TaskAttachmentLookupDto : TaskAttachmentDto
    {
        public int TaskId { get; set; }
    }
}
