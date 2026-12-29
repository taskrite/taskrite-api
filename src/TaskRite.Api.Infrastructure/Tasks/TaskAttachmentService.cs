using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskAttachmentService : ITaskAttachmentService
{
    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskAttachmentService> _logger;

    public TaskAttachmentService(IConfiguration configuration, ILogger<TaskAttachmentService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<CreateAttachmentResponseDto>> AddAttachmentAsync(
        int taskId,
        int userId,
        AddAttachmentRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Url))
        {
            return OperationResult<CreateAttachmentResponseDto>.Validation("File name and URL are required!");
        }

        if (userId <= 0)
        {
            return OperationResult<CreateAttachmentResponseDto>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var task = await GetTaskAttachmentAccessAsync(connection, taskId);
            if (task == null)
            {
                return OperationResult<CreateAttachmentResponseDto>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId))
            {
                return OperationResult<CreateAttachmentResponseDto>.Forbidden("You do not have permission for this task");
            }

            var attachmentId = await connection.ExecuteScalarAsync<int>($@"
                INSERT INTO dbo.TaskAttachments (TaskId, Name, Url, Size, UploadedAt, UploadedBy)
                VALUES (@TaskId, @Name, @Url, @Size, {TurkeySqlTime.Now}, @UploadedBy){_database.Dialect.ReturnIdentity("Id")}",
                new
                {
                    TaskId = taskId,
                    Name = request.Name.Trim(),
                    Url = request.Url.Trim(),
                    Size = request.Size ?? string.Empty,
                    UploadedBy = userId
                });

            return OperationResult<CreateAttachmentResponseDto>.Success(new CreateAttachmentResponseDto
            {
                Id = attachmentId
            });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to add task attachment for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<CreateAttachmentResponseDto>.Unexpected("Could not add the file");
        }
    }

    public async Task<OperationResult<SuccessResponseDto>> DeleteAttachmentAsync(
        int taskId,
        int attachmentId,
        int userId)
    {
        if (userId <= 0)
        {
            return OperationResult<SuccessResponseDto>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var task = await GetTaskAttachmentAccessAsync(connection, taskId);
            if (task == null)
            {
                return OperationResult<SuccessResponseDto>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden("You do not have permission for this task");
            }

            if (!await CanDeleteAttachmentAsync(connection, task.ProductId, taskId, attachmentId, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden("You can only delete files you added");
            }

            var deletedRows = await connection.ExecuteAsync(
                "DELETE FROM TaskAttachments WHERE Id = @Id AND TaskId = @TaskId",
                new { Id = attachmentId, TaskId = taskId });

            if (deletedRows == 0)
            {
                return OperationResult<SuccessResponseDto>.NotFound("File not found");
            }

            return OperationResult<SuccessResponseDto>.Success(new SuccessResponseDto
            {
                Message = "File deleted",
                Success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to delete task attachment {AttachmentId} for task {TaskId}", FailureCode.Of(ex), attachmentId, taskId);
            return OperationResult<SuccessResponseDto>.Unexpected("Could not delete the file");
        }
    }

    /// <summary>The uploader, or a member who may delete tasks. An unknown uploader counts as somebody else.</summary>
    private static async Task<bool> CanDeleteAttachmentAsync(DbConnection connection, int productId, int taskId, int attachmentId, int userId)
    {
        var uploadedByOther = await connection.ExecuteScalarAsync<bool>(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM dbo.TaskAttachments
                WHERE Id = @AttachmentId AND TaskId = @TaskId AND ISNULL(UploadedBy, 0) <> @UserId
            ) THEN 1 ELSE 0 END AS bit)",
            new { AttachmentId = attachmentId, TaskId = taskId, UserId = userId });
        return !uploadedByOther
            || await connection.ExecuteScalarAsync<bool>(MemberPermissionSql.DeleteTaskContent, new { ProductId = productId, UserId = userId });
    }


    private static Task<TaskAttachmentAccessDto?> GetTaskAttachmentAccessAsync(DbConnection connection, int taskId)
    {
        return connection.QueryFirstOrDefaultAsync<TaskAttachmentAccessDto>(
            "SELECT Id, ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0",
            new { Id = taskId });
    }

    private sealed class TaskAttachmentAccessDto
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
    }
}
