using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskDetailQueryService : ITaskDetailQueryService
{
    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly ILogger<TaskDetailQueryService> _logger;

    public TaskDetailQueryService(IConfiguration configuration, ILogger<TaskDetailQueryService> logger)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<TaskDetailResponseDto>> GetTaskAsync(int taskId, int userId)
    {
        if (userId == 0)
        {
            return OperationResult<TaskDetailResponseDto>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var productId = await connection.QueryFirstOrDefaultAsync<int?>(@"
                SELECT t.ProductId
                FROM dbo.Tasks t
                WHERE t.Id = @Id
                  AND t.IsDeleted = 0",
                new { Id = taskId });

            if (!productId.HasValue)
            {
                return OperationResult<TaskDetailResponseDto>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
            {
                return OperationResult<TaskDetailResponseDto>.Forbidden("You do not have permission for this task");
            }

            var task = await LoadTaskAsync(connection, taskId);
            if (task == null)
            {
                return OperationResult<TaskDetailResponseDto>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId))
            {
                return OperationResult<TaskDetailResponseDto>.Forbidden("You do not have permission for this task");
            }

            var currentSprintId = await TaskSprintLookup.GetActiveSprintIdAsync(connection, task.ProductId);
            var sprints = await LoadSprintsAsync(connection, taskId, currentSprintId);
            var comments = await LoadCommentsAsync(connection, taskId);
            var attachments = await LoadAttachmentsAsync(connection, taskId);

            return OperationResult<TaskDetailResponseDto>.Success(ToResponse(task, sprints, comments, attachments));
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load task detail for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskDetailResponseDto>.Unexpected("Could not load the task");
        }
    }

    private async Task<TaskDetailSqlDto?> LoadTaskAsync(DbConnection connection, int taskId)
    {
        return await connection.QueryFirstOrDefaultAsync<TaskDetailSqlDto>(@"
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
                t.DueDate,
                t.Tags,
                t.CreatedAt,
                t.UpdatedAt,
                t.StoryPoints,
                t.BacklogOrder,
                " + TaskPlanningSchema.Columns() + @"
                t.SprintRevision,
                t.BranchName
            FROM Tasks t
            LEFT JOIN ProductColumns pc ON pc.Id = t.ProductColumnId
            LEFT JOIN Principals p ON p.ID = t.AssigneePrincipalId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = p.User_ID
            WHERE t.Id = @Id
              AND t.IsDeleted = 0",
            new { Id = taskId });
    }

    private static async Task<List<TaskSprintDto>> LoadSprintsAsync(DbConnection connection, int taskId, int? currentSprintId)
    {
        return (await connection.QueryAsync<TaskSprintDto>(@"
            SELECT
                tsa.SprintId AS Id,
                ts.Name,
                CASE WHEN ts.Id = @CurrentSprintId THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS IsCurrent,
                ts.StartDate,
                ts.EndDate
            FROM TaskSprintAssignments tsa
            INNER JOIN TaskSprints ts ON ts.Id = tsa.SprintId AND ts.IsDeleted = 0
            WHERE tsa.TaskId = @TaskId
              AND tsa.IsDeleted = 0",
            new
            {
                TaskId = taskId,
                CurrentSprintId = currentSprintId
            })).ToList();
    }

    private static async Task<List<TaskCommentDto>> LoadCommentsAsync(DbConnection connection, int taskId)
    {
        return (await connection.QueryAsync<TaskCommentDto>(@"
            SELECT
                " + TaskSqlFragments.CommentColumns + @"
            FROM TaskComments tc
            LEFT JOIN Principals p ON p.ID = tc.Principal_ID
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = p.User_ID
            WHERE tc.TaskId = @TaskId
              AND (tc.IsDeleted = 0 OR tc.IsDeleted IS NULL)",
            new { TaskId = taskId })).ToList();
    }

    private static async Task<List<TaskAttachmentDto>> LoadAttachmentsAsync(DbConnection connection, int taskId)
    {
        return (await connection.QueryAsync<TaskAttachmentDto>(@"
            SELECT Id, Name, Url, Size, UploadedAt
            FROM TaskAttachments
            WHERE TaskId = @TaskId",
            new { TaskId = taskId })).ToList();
    }

    private static TaskDetailResponseDto ToResponse(
        TaskDetailSqlDto task,
        List<TaskSprintDto> sprints,
        List<TaskCommentDto> comments,
        List<TaskAttachmentDto> attachments)
    {
        var selectedSprint = sprints.FirstOrDefault(x => x.IsCurrent)
            ?? sprints.FirstOrDefault();

        var detail = new TaskDetailResponseDto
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
            SprintIds = sprints.Select(x => x.Id).ToList(),
            Sprints = sprints,
            StoryPoints = task.StoryPoints,
            BacklogOrder = task.BacklogOrder,
            SprintRevision = task.SprintRevision,
            Revision = task.Revision,
            BranchName = task.BranchName,
            Comments = comments,
            Attachments = attachments
        };
        task.CopyReadFieldsTo(detail);
        return detail;
    }
}
