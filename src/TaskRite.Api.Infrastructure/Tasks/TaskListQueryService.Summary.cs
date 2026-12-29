using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;

namespace TaskRite.Api.Infrastructure.Tasks;

// Paged task summaries: counts and a short description instead of full comments, attachments and text.
public sealed partial class TaskListQueryService
{
    private const int MaxSummaryPage = 100_000;
    private const int MaxSummaryPageSize = 250;

    /// <summary>Scope value for tasks that are in no active or planned sprint.</summary>
    private const int BacklogScope = 0;

    // @SprintId: NULL = every task of the product, 0 = backlog, otherwise the tasks of that sprint.
    // Older products keep a sprint named "backlog"; membership in it does not take a task out of the backlog.
    private const string SummaryFilter = @"
        WHERE t.ProductId=@ProductId AND t.IsDeleted=0 AND (
            CAST(@SprintId AS int) IS NULL
            OR (@SprintId=0
                AND (t.BacklogSourceSprintId IS NOT NULL
                    OR NOT EXISTS(SELECT 1 FROM TaskSprintAssignments olda
                        JOIN TaskSprints olds ON olds.Id=olda.SprintId
                        WHERE olda.TaskId=t.Id AND olda.IsDeleted=0 AND olds.IsDeleted=0
                            AND LOWER(LTRIM(RTRIM(olds.Name)))<>'backlog'))
                AND NOT EXISTS(SELECT 1 FROM TaskSprintAssignments tsa
                    JOIN TaskSprints ps ON ps.Id=tsa.SprintId AND ps.ProductId=t.ProductId
                    WHERE tsa.TaskId=t.Id AND tsa.IsDeleted=0 AND ps.IsDeleted=0
                        AND ps.Status IN('active','planned') AND LOWER(LTRIM(RTRIM(ps.Name)))<>'backlog'))
            OR (@SprintId>0
                AND EXISTS(SELECT 1 FROM TaskSprintAssignments tsa
                    WHERE tsa.TaskId=t.Id AND tsa.SprintId=@SprintId AND tsa.IsDeleted=0)))";

    // Counts use existing TaskId indexes, without transferring text/file metadata.
    private const string SummaryColumns = @"LEFT(ISNULL(t.Description,''),512) AS DescriptionPreview,
            (SELECT COUNT(1) FROM TaskComments c WHERE c.TaskId=t.Id AND (c.IsDeleted=0 OR c.IsDeleted IS NULL)) AS CommentCount,
            (SELECT COUNT(1) FROM TaskAttachments f WHERE f.TaskId=t.Id) AS AttachmentCount,
            (SELECT COUNT(1) FROM TaskSubTasks st WHERE st.TaskId=t.Id) AS SubtaskCount,
            (SELECT COUNT(1) FROM TaskSubTasks st WHERE st.TaskId=t.Id AND st.IsCompleted=1) AS CompletedSubtaskCount,";

    public async Task<OperationResult<TaskPagedResult<TaskSummaryDto>>> GetSummaryAsync(int productId, bool currentSprintOnly,
        int? sprintId, int page, int pageSize, int userId, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return OperationResult<TaskPagedResult<TaskSummaryDto>>.Unauthorized();
        if (productId <= 0 || sprintId is < 0 || page is < 1 or > MaxSummaryPage || pageSize is < 1 or > MaxSummaryPageSize)
            return OperationResult<TaskPagedResult<TaskSummaryDto>>.Validation("Invalid summary scope or pagination.");

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await TaskOrderingSchema.EnsureAsync(connection, ct: cancellationToken);
        if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, cancellationToken))
            return OperationResult<TaskPagedResult<TaskSummaryDto>>.Forbidden();
        if (sprintId is > 0 && !await SprintExistsAsync(connection, productId, sprintId.Value, cancellationToken))
            return OperationResult<TaskPagedResult<TaskSummaryDto>>.NotFound();

        var currentSprintId = currentSprintOnly || !sprintId.HasValue
            ? await TaskSprintLookup.GetActiveSprintIdAsync(connection, productId, cancellationToken)
            : null;
        if (currentSprintOnly && !currentSprintId.HasValue)
            return OperationResult<TaskPagedResult<TaskSummaryDto>>.Success(CreatePage<TaskSummaryDto>([], page, pageSize, totalCount: 0));

        var scopeSprintId = currentSprintOnly ? currentSprintId : sprintId;
        if (!currentSprintOnly && sprintId is > 0 && await IsBacklogSprintAsync(connection, productId, sprintId.Value, cancellationToken))
            scopeSprintId = BacklogScope;

        var filterValues = new { ProductId = productId, SprintId = scopeSprintId, Offset = (page - 1) * pageSize, PageSize = pageSize };
        var totalCount = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM Tasks t" + SummaryFilter, filterValues, cancellationToken: cancellationToken));
        var items = (await connection.QueryAsync<TaskSummaryDto>(new CommandDefinition(
            CoreTaskProjection.Replace("t.Description,", SummaryColumns) + CoreTaskJoins + SummaryFilter + @"
            ORDER BY " + TaskOrderingSchema.BacklogOrderExpression() + @",t.UpdatedAt DESC,t.Id DESC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY",
            filterValues, cancellationToken: cancellationToken))).ToList();

        await AddSprintsAsync(connection, items, scopeSprintId ?? currentSprintId, productId, cancellationToken);
        return OperationResult<TaskPagedResult<TaskSummaryDto>>.Success(CreatePage(items, page, pageSize, totalCount));
    }

    private static Task<bool> SprintExistsAsync(DbConnection connection, int productId, int sprintId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM TaskSprints WHERE Id=@SprintId AND ProductId=@ProductId AND IsDeleted=0) THEN 1 ELSE 0 END AS bit)",
            new { SprintId = sprintId, ProductId = productId }, cancellationToken: cancellationToken));

    private static Task<bool> IsBacklogSprintAsync(DbConnection connection, int productId, int sprintId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS(
                SELECT 1 FROM dbo.TaskSprints
                WHERE Id=@SprintId AND ProductId=@ProductId AND LOWER(LTRIM(RTRIM(Name)))='backlog' AND IsDeleted=0
            ) THEN 1 ELSE 0 END AS bit)",
            new { SprintId = sprintId, ProductId = productId }, cancellationToken: cancellationToken));

    private static async Task AddSprintsAsync(
        DbConnection connection, List<TaskSummaryDto> items, int? currentSprintId, int productId, CancellationToken cancellationToken)
    {
        var sprintsByTask = await TaskListItemComposer.LoadSprintLookupAsync(
            connection, items.Select(item => item.Id).ToArray(), currentSprintId, cancellationToken, productId);
        foreach (var item in items)
        {
            item.AssigneeId = item.AssigneeUserId;
            item.Sprints = sprintsByTask.GetValueOrDefault(item.Id) ?? [];
            var displayedSprint = TaskSprintLookup.SelectDisplayed(item.Sprints);
            item.SprintId = displayedSprint?.Id;
            item.SprintName = displayedSprint?.Name;
            item.SprintIds = item.Sprints.Select(sprint => sprint.Id).ToList();
        }
    }
}
