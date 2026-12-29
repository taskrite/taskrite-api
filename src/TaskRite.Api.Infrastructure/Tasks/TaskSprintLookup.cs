using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Sprint questions that several task services ask.</summary>
internal static class TaskSprintLookup
{
    public static async Task<bool> SprintBelongsToProductAsync(DbConnection connection, int sprintId, int productId)
    {
        var sprintProductId = await connection.QueryFirstOrDefaultAsync<int?>(@"
            SELECT ProductId
            FROM TaskSprints
            WHERE Id = @Id
              AND IsDeleted = 0",
            new { Id = sprintId });

        return sprintProductId.HasValue && sprintProductId.Value == productId;
    }

    /// <summary>True when every requested sprint is in the product; also true when none is requested.</summary>
    public static async Task<bool> SprintsBelongToProductAsync(DbConnection connection, IEnumerable<int>? sprintIds, int productId)
    {
        foreach (var sprintId in (sprintIds ?? []).Distinct())
        {
            if (!await SprintBelongsToProductAsync(connection, sprintId, productId))
            {
                return false;
            }
        }

        return true;
    }

    public static async Task<int?> GetActiveSprintIdAsync(DbConnection connection, int productId, CancellationToken cancellationToken = default)
    {
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT MAX(Id)
            FROM TaskSprints
            WHERE ProductId = @ProductId
              AND IsDeleted = 0
              AND Status = 'active'",
            new { ProductId = productId }, cancellationToken: cancellationToken));
    }

    /// <summary>The sprints a task belongs to; the newest sprint of the product counts as current.</summary>
    public static async Task<List<TaskSprintView>> GetTaskSprintsAsync(
        DbConnection connection,
        int productId,
        int taskId)
    {
        var currentSprintId = await GetLatestSprintIdAsync(connection, productId);
        var assignments = await connection.QueryAsync<TaskSprintMembershipRow>(@"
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
            WHERE tsa.TaskId = @TaskId
              AND tsa.IsDeleted = 0
            ORDER BY ts.Id",
            new { TaskId = taskId, CurrentSprintId = currentSprintId });

        return assignments.Select(row => row.ToView()).ToList();
    }

    private static async Task<int?> GetLatestSprintIdAsync(DbConnection connection, int productId)
    {
        return await connection.ExecuteScalarAsync<int?>(@"
            SELECT MAX(Id)
            FROM TaskSprints
            WHERE ProductId = @ProductId
              AND IsDeleted = 0",
            new { ProductId = productId });
    }

    /// <summary>The sprint a task is shown under: the current one, otherwise the first it belongs to.</summary>
    public static TaskSprintView? SelectDisplayed(IReadOnlyCollection<TaskSprintView> sprints) =>
        sprints.FirstOrDefault(sprint => sprint.IsCurrent) ?? sprints.FirstOrDefault();
}

/// <summary>One sprint membership of a task, as selected from TaskSprintAssignments.</summary>
internal sealed class TaskSprintMembershipRow
{
    public int TaskId { get; set; }
    public int SprintId { get; set; }
    public string SprintName { get; set; } = string.Empty;
    public bool IsCurrent { get; set; }
    public DateTime? AddedAt { get; set; }

    public TaskSprintView ToView() => new()
    {
        Id = SprintId,
        Name = SprintName,
        IsCurrent = IsCurrent,
        AddedAt = AddedAt is { } addedAt ? DateTime.SpecifyKind(addedAt, DateTimeKind.Utc) : null
    };
}
