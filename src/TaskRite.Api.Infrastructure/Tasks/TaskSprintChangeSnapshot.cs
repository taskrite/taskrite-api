using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// A task as it stands after its sprints changed. It is returned to the caller as is, so its members are part of the
/// response contract, and it is the source of the <c>TaskUpdated</c> realtime event.
/// </summary>
internal sealed class TaskSprintChangeSnapshot
{
    public string? Revision { get; set; }
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public int? ProductColumnId { get; set; }
    public string? ColumnLabel { get; set; }
    public string? ColumnStatus { get; set; }
    public string? Priority { get; set; }
    public string? Assignee { get; set; }
    public int? AssigneeId { get; set; }
    public int? AssigneePrincipalId { get; set; }
    public string? AssigneeType { get; set; }
    public int? AssigneeUserId { get; set; }
    public string? AssigneeAvatarUrl { get; set; }
    public string? AssigneeProfileImageUrl { get; set; }
    public string? DueDate { get; set; }
    public string? Tags { get; set; }
    public string? BranchName { get; set; }
    public int? StoryPoints { get; set; }
    public int? BacklogOrder { get; set; }
    public long SprintRevision { get; set; }

    internal static async Task<TaskSprintChangeSnapshot?> LoadAsync(
        DbConnection connection,
        DbTransaction transaction,
        IConfiguration configuration,
        int taskId)
    {
        return await connection.QueryFirstOrDefaultAsync<TaskSprintChangeSnapshot>(@"
            SELECT " + TaskConcurrency.Projection(configuration) + @"
                t.SprintRevision,
                t.Id,
                t.ProductId,
                t.Title,
                t.Description,
                t.ProductColumnId,
                pc.ColumnLabel,
                pc.Status AS ColumnStatus,
                t.Priority,
                COALESCE(
                    CASE
                        WHEN p.Principal_Type = 'USER' THEN
                            NULLIF(" + TaskSqlFragments.UserFullName + @", '')
                        ELSE NULLIF(p.Display_Name, '')
                    END,
                    t.Assignee
                ) AS Assignee,
                t.AssigneeId,
                t.AssigneePrincipalId,
                p.Principal_Type AS AssigneeType,
                p.User_ID AS AssigneeUserId,
                up.AvatarUrl AS AssigneeAvatarUrl,
                up.AvatarUrl AS AssigneeProfileImageUrl,
                t.DueDate,
                t.Tags,
                t.BranchName,
                t.StoryPoints,
                t.BacklogOrder,
                t.SprintRevision
            FROM Tasks t
            LEFT JOIN ProductColumns pc
                ON pc.Id = t.ProductColumnId
            LEFT JOIN Principals p
                ON p.ID = t.AssigneePrincipalId
            LEFT JOIN dbo.User_Profiles up
                ON up.User_ID = p.User_ID
            WHERE t.Id = @Id
              AND t.IsDeleted = 0",
            new { Id = taskId },
            transaction);
    }

    internal async Task<object> BuildRealtimePayloadAsync(DbConnection connection)
    {
        var taskSprintItems = await TaskSprintLookup.GetTaskSprintsAsync(connection, ProductId, Id);
        var selectedSprint = TaskSprintLookup.SelectDisplayed(taskSprintItems);

        return new
        {
            Id,
            Revision,
            ProductId,
            Title,
            Description,
            ProductColumnId,
            Priority,
            Assignee,
            AssigneeId = AssigneeUserId,
            AssigneePrincipalId,
            AssigneeType,
            AssigneeUserId,
            AssigneeAvatarUrl,
            AssigneeProfileImageUrl,
            DueDate,
            Tags,
            CreatedAt = (object?)null,
            UpdatedAt = DateTime.UtcNow.ToString("o"),
            SprintId = selectedSprint?.Id,
            SprintName = selectedSprint?.Name,
            SprintIds = taskSprintItems.Select(x => x.Id).ToList(),
            Sprints = taskSprintItems,
            StoryPoints,
            BacklogOrder,
            SprintRevision,
            BranchName,
            Comments = new List<object>(),
            Attachments = new List<object>()
        };
    }
}
