using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed partial class TaskListQueryService : ITaskListQueryService
{
    private string CoreTaskProjection => @"
        SELECT " + TaskConcurrency.Projection(_configuration) + @"
            t.Id,
            t.ProductId,
            t.Title,
            t.Description,
            t.ProductColumnId,
            pc.Status AS Status,
            pc.ColumnLabel AS StatusLabel,
            t.Priority,
            " + TaskSqlFragments.AssigneeName + @" AS Assignee,
            t.AssigneePrincipalId,
            p.Principal_Type AS AssigneeType,
            p.User_ID AS AssigneeUserId,
            up.AvatarUrl AS AssigneeAvatarUrl,
            up.AvatarUrl AS AssigneeProfileImageUrl,
            t.DueDate,
            t.Tags,
            t.CreatedAt,
            t.UpdatedAt,
            t.StoryPoints,
            t.BacklogOrder,
            " + TaskOrderingSchema.Columns() + TaskPlanningSchema.Columns() + @"
            t.SprintRevision,
            t.BranchName
        FROM Tasks t";

    private static string CoreTaskJoins => TaskOrderingSchema.Joins() + @"
        LEFT JOIN ProductColumns pc
            ON pc.Id = t.ProductColumnId
        LEFT JOIN Principals p
            ON p.ID = t.AssigneePrincipalId
        LEFT JOIN dbo.User_Profiles up
            ON up.User_ID = p.User_ID";

    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly ILogger<TaskListQueryService> _logger;

    public TaskListQueryService(IConfiguration configuration, ILogger<TaskListQueryService> logger)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>> GetTasksAsync(
        int productId,
        bool currentSprintOnly,
        int userId)
    {
        if (userId == 0)
        {
            return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await TaskOrderingSchema.EnsureAsync(connection);

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
            {
                return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Forbidden();
            }

            var currentSprintId = await TaskSprintLookup.GetActiveSprintIdAsync(connection, productId);
            if (currentSprintOnly && !currentSprintId.HasValue)
            {
                return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Success(new List<TaskDetailResponseReturnDto>());
            }

            var parameters = new DynamicParameters();
            parameters.Add("ProductId", productId);
            parameters.Add("CurrentSprintOnly", currentSprintOnly);
            parameters.Add("CurrentSprintId", currentSprintId);

            var tasks = (await connection.QueryAsync<TaskListRawDto>(
                CoreTaskProjection + CoreTaskJoins + @"
                WHERE t.ProductId = @ProductId
                  AND t.IsDeleted = 0
                  AND (
                        @CurrentSprintOnly = 0
                        OR EXISTS (
                            SELECT 1
                            FROM TaskSprintAssignments tsa
                            WHERE tsa.TaskId = t.Id
                              AND tsa.SprintId = @CurrentSprintId
                              AND tsa.IsDeleted = 0
                        )
                      )
                ORDER BY " + TaskOrderingSchema.BacklogOrderExpression() + @", t.UpdatedAt DESC",
                parameters)).ToList();

            var items = await TaskListItemComposer.ComposeAsync(connection, tasks, currentSprintId);
            return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Success(items);
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load tasks for product {ProductId}", FailureCode.Of(ex), productId);
            return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Unexpected("Could not load tasks");
        }
    }

    public async Task<OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>> SearchTasksAsync(
        int productId, string query, int limit, int userId)
    {
        if (userId <= 0)
            return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Unauthorized("Invalid token.");
        var term = query?.Trim() ?? string.Empty;
        if (productId <= 0 || term.Length < 2 || term.Length > 200)
            return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Validation("Search requires a product and 2–200 characters.");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await TaskOrderingSchema.EnsureAsync(connection);
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
                return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Forbidden();
            var tasks = (await connection.QueryAsync<TaskListRawDto>(
                CoreTaskProjection + CoreTaskJoins + @"
                WHERE t.ProductId = @ProductId AND t.IsDeleted = 0
                  AND (CAST(t.Id AS varchar(20)) LIKE @Pattern ESCAPE '~'
                    OR t.Title LIKE @Pattern ESCAPE '~' OR t.Description LIKE @Pattern ESCAPE '~'
                    OR t.Priority LIKE @Pattern ESCAPE '~' OR pc.Status LIKE @Pattern ESCAPE '~'
                    OR CONCAT(up.Name, ' ', up.Surname, ' ', p.Display_Name) LIKE @Pattern ESCAPE '~')
                ORDER BY t.UpdatedAt DESC, t.Id DESC
                OFFSET 0 ROWS FETCH NEXT @Limit ROWS ONLY",
                new { ProductId = productId, Pattern = TaskSearchPattern.LiteralContains(term), Limit = Math.Clamp(limit, 1, 50) })).ToList();
            var sprintId = await TaskSprintLookup.GetActiveSprintIdAsync(connection, productId);
            return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Success(await TaskListItemComposer.ComposeAsync(connection, tasks, sprintId));
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Task search failed for product {ProductId}", FailureCode.Of(ex), productId);
            return OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Unexpected("Task search failed.");
        }
    }

    public async Task<OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>> GetTasksBySprintAsync(
        int sprintId,
        int productId,
        int page,
        int pageSize,
        int userId)
    {
        if (userId == 0)
        {
            return OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            await TaskOrderingSchema.EnsureAsync(connection);

            var sprintInfo = await ResolveSprintAsync(connection, sprintId, productId);
            if (sprintInfo == null)
            {
                return OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>.NotFound("Sprint not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, sprintInfo.ProductId, userId))
            {
                return OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>.Forbidden();
            }

            page = page <= 0 ? 1 : page;
            pageSize = pageSize <= 0 ? 20 : Math.Min(pageSize, 250);
            var offset = (page - 1) * pageSize;

            var (totalCount, tasks) = sprintId == 0
                ? await LoadBacklogTasksAsync(connection, sprintInfo.ProductId, offset, pageSize)
                : await LoadSprintTasksAsync(connection, sprintId, sprintInfo.ProductId, offset, pageSize);

            var items = await TaskListItemComposer.ComposeAsync(connection, tasks, sprintId);
            return OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>.Success(CreatePage(items, page, pageSize, totalCount));
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load sprint tasks for sprint {SprintId} and product {ProductId}", FailureCode.Of(ex), sprintId, productId);
            return OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>.Unexpected("Could not load sprint tasks");
        }
    }

    private static TaskPagedResult<T> CreatePage<T>(List<T> items, int page, int pageSize, int totalCount) => new()
    {
        Items = items,
        Page = page,
        PageSize = pageSize,
        TotalCount = totalCount,
        // An empty list still has one (empty) page.
        TotalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize))
    };


    private static async Task<SprintDto?> ResolveSprintAsync(DbConnection connection, int sprintId, int productId)
    {
        if (sprintId == 0)
        {
            return new SprintDto
            {
                Id = 0,
                ProductId = productId,
                Name = "Backlog",
                Status = "Backlog"
            };
        }

        return await connection.QueryFirstOrDefaultAsync<SprintDto>(@"
            SELECT Id, ProductId, Name, Status
            FROM TaskSprints
            WHERE Id = @SprintId
              AND IsDeleted = 0",
            new { SprintId = sprintId });
    }

    private async Task<(int TotalCount, List<TaskListRawDto> Tasks)> LoadBacklogTasksAsync(
        DbConnection connection,
        int productId,
        int offset,
        int pageSize)
    {
        var totalCount = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*)
            FROM Tasks t
            WHERE t.ProductId = @ProductId
              AND t.IsDeleted = 0
              AND NOT EXISTS (
                  SELECT 1
                  FROM TaskSprintAssignments tsa
                  WHERE tsa.TaskId = t.Id
                    AND tsa.IsDeleted = 0
              )",
            new { ProductId = productId });

        var tasks = (await connection.QueryAsync<TaskListRawDto>(
            CoreTaskProjection + CoreTaskJoins + @"
            WHERE t.ProductId = @ProductId
              AND t.IsDeleted = 0
              AND NOT EXISTS (
                  SELECT 1
                  FROM TaskSprintAssignments tsa
                  WHERE tsa.TaskId = t.Id
                    AND tsa.IsDeleted = 0
              )
            ORDER BY " + TaskOrderingSchema.BacklogOrderExpression() + @", t.UpdatedAt DESC
            OFFSET @Offset ROWS
            FETCH NEXT @PageSize ROWS ONLY",
            new
            {
                ProductId = productId,
                Offset = offset,
                PageSize = pageSize
            })).ToList();

        return (totalCount, tasks);
    }

    private async Task<(int TotalCount, List<TaskListRawDto> Tasks)> LoadSprintTasksAsync(
        DbConnection connection,
        int sprintId,
        int productId,
        int offset,
        int pageSize)
    {
        var countParameters = new DynamicParameters();
        countParameters.Add("SprintId", sprintId);
        countParameters.Add("ProductId", productId);

        var totalCount = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(DISTINCT t.Id)
            FROM Tasks t
            INNER JOIN TaskSprintAssignments tsa
                ON tsa.TaskId = t.Id
            WHERE tsa.SprintId = @SprintId
              AND tsa.IsDeleted = 0
              AND t.ProductId = @ProductId
              AND t.IsDeleted = 0",
            countParameters);

        var taskParameters = new DynamicParameters();
        taskParameters.Add("SprintId", sprintId);
        taskParameters.Add("ProductId", productId);
        taskParameters.Add("Offset", offset);
        taskParameters.Add("PageSize", pageSize);

        var tasks = (await connection.QueryAsync<TaskListRawDto>(
            CoreTaskProjection + @"
            INNER JOIN TaskSprintAssignments tsa
                ON tsa.TaskId = t.Id" + CoreTaskJoins + @"
            WHERE tsa.SprintId = @SprintId
              AND tsa.IsDeleted = 0
              AND t.ProductId = @ProductId
              AND t.IsDeleted = 0
            GROUP BY " + TaskConcurrency.GroupBy(_configuration) + @"
                t.Id,
                t.ProductId,
                t.Title,
                t.Description,
                t.ProductColumnId,
                pc.Status,
                pc.ColumnLabel,
                t.Priority,
                p.Display_Name,
                up.Name,
                up.Surname,
                up.AvatarUrl,
                t.AssigneePrincipalId,
                p.Principal_Type,
                p.User_ID,
                t.DueDate,
                t.Tags,
                t.CreatedAt,
                t.UpdatedAt,
                t.StoryPoints,
                t.BacklogOrder,
                t.SprintRevision,
                t.BranchName" + TaskOrderingSchema.GroupBy() + TaskPlanningSchema.GroupBy() + @"
            ORDER BY " + TaskOrderingSchema.BacklogOrderExpression() + @", t.UpdatedAt DESC
            OFFSET @Offset ROWS
            FETCH NEXT @PageSize ROWS ONLY",
            taskParameters)).ToList();

        return (totalCount, tasks);
    }
}
