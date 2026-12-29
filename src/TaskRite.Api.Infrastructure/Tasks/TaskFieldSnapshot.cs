using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// The task as column and assignee changes read and return it. It is serialized to clients as it is,
/// so the order of the properties is part of the response.
/// </summary>
internal sealed class TaskFieldSnapshot
{
    public string? Revision { get; set; }
    public long SprintRevision { get; set; }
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
}

internal static class TaskFieldSnapshotReader
{
    public static async Task<TaskFieldSnapshot?> LoadAsync(
        IConfiguration configuration,
        DbConnection connection,
        int taskId,
        DbTransaction? transaction = null)
    {
        return await connection.QueryFirstOrDefaultAsync<TaskFieldSnapshot>(@"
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
                t.BacklogOrder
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
}
