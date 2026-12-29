using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskCommentService : ITaskCommentService
{
    private readonly TaskRiteDatabase _database;
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<TaskCommentService> _logger;
    private readonly INotificationDispatcher? _notifications;

    public TaskCommentService(
        IConfiguration configuration,
        IRealtimeNotifier realtime,
        ILogger<TaskCommentService> logger,
        INotificationDispatcher? notifications = null)
    {
        _notifications = notifications;
        _database = TaskRiteDatabase.From(configuration);
        _realtime = realtime;
        _logger = logger;
    }

    public async Task<OperationResult<TaskCommentCreateResult>> AddCommentAsync(int taskId, int userId, AddCommentRequest request)
    {
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Text))
            {
                return OperationResult<TaskCommentCreateResult>.Validation("Comment text is required!");
            }

            if (userId == 0)
            {
                return OperationResult<TaskCommentCreateResult>.Unauthorized("Invalid token");
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var productId = await GetTaskProductIdAsync(connection, taskId);
            if (productId == null)
            {
                return OperationResult<TaskCommentCreateResult>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
            {
                return OperationResult<TaskCommentCreateResult>.Forbidden("You do not have permission for this task");
            }

            var authorPrincipalId = await ResolveUserPrincipalId(connection, userId);
            var author = await LoadAuthorAsync(connection, userId);
            var d = _database.Dialect;
            var savedComment = await connection.QuerySingleAsync<TaskCommentCreateResult>(
                $@"
                    INSERT INTO TaskComments (TaskId, Author, Principal_ID, Text, CreatedAt)
                    {d.Output("inserted.Id, inserted.CreatedAt")}
                    VALUES (@TaskId, @Author, @PrincipalId, @Text, {TurkeySqlTime.Now}){d.Returning("Id, CreatedAt")}",
                new
                {
                    TaskId = taskId,
                    Author = author.Name,
                    PrincipalId = authorPrincipalId,
                    Text = request.Text
                });

            savedComment.Author = author.Name;
            savedComment.AuthorId = authorPrincipalId;
            savedComment.AuthorUserId = userId;
            savedComment.Text = request.Text;
            savedComment.AvatarUrl = author.AvatarUrl;
            savedComment.ProfileImageUrl = author.AvatarUrl;

            await PublishCommentAddedAsync(productId.Value, taskId, savedComment);
            await TaskWatcherNotifications.NotifyAsync(connection, _notifications, _logger, taskId, userId, TaskWatcherNotifications.CommentKind);

            return OperationResult<TaskCommentCreateResult>.Success(savedComment);
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to add task comment for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<TaskCommentCreateResult>.Unexpected("Could not add the comment");
        }
    }

    public async Task<OperationResult> DeleteCommentAsync(int taskId, int commentId, int userId)
    {
        try
        {
            if (userId == 0)
            {
                return OperationResult.Unauthorized("Invalid token");
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var productId = await GetTaskProductIdAsync(connection, taskId);
            if (productId == null)
            {
                return OperationResult.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
            {
                return OperationResult.Forbidden("You do not have permission for this task");
            }

            if (!await CanDeleteCommentAsync(connection, productId.Value, taskId, commentId, userId))
            {
                return OperationResult.Forbidden("You can only delete your own comment");
            }

            await connection.ExecuteAsync(
                "DELETE FROM TaskComments WHERE Id = @Id AND TaskId = @TaskId",
                new { Id = commentId, TaskId = taskId });

            try
            {
                await _realtime.Clients.Group(SignalRGroupNames.Product(productId.Value)).SendAsync("TaskCommentDeleted", new
                {
                    Id = commentId,
                    TaskId = taskId
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning("FailureType={FailureType} Failed to broadcast task comment delete for task {TaskId}", FailureCode.Of(ex), taskId);
            }

            return OperationResult.Success("Comment deleted");
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to delete task comment {CommentId} for task {TaskId}", FailureCode.Of(ex), commentId, taskId);
            return OperationResult.Unexpected("Could not delete the comment");
        }
    }

    /// <summary>
    /// The author, or a member who may delete tasks. A comment that is already gone counts as deletable, so a repeated delete succeeds.
    /// </summary>
    private static async Task<bool> CanDeleteCommentAsync(DbConnection connection, int productId, int taskId, int commentId, int userId)
    {
        var writtenByOther = await connection.ExecuteScalarAsync<bool>(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1
                FROM TaskComments tc
                LEFT JOIN dbo.Principals p ON p.ID = tc.Principal_ID AND p.Principal_Type = 'USER'
                WHERE tc.Id = @CommentId AND tc.TaskId = @TaskId
                  AND ISNULL(p.User_ID, 0) <> @UserId
            ) THEN 1 ELSE 0 END AS bit)",
            new { CommentId = commentId, TaskId = taskId, UserId = userId });
        return !writtenByOther
            || await connection.ExecuteScalarAsync<bool>(MemberPermissionSql.DeleteTaskContent, new { ProductId = productId, UserId = userId });
    }

    private async Task PublishCommentAddedAsync(int productId, int taskId, TaskCommentCreateResult comment)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(productId)).SendAsync("TaskCommentAdded", new
            {
                Id = comment.Id,
                TaskId = taskId,
                Author = comment.Author,
                AuthorId = comment.AuthorId,
                AuthorType = "USER",
                AuthorUserId = comment.AuthorUserId,
                AvatarUrl = comment.AvatarUrl,
                ProfileImageUrl = comment.ProfileImageUrl,
                Text = comment.Text,
                CreatedAt = comment.CreatedAt.ToString("o")
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Failed to broadcast task comment create for task {TaskId}", FailureCode.Of(ex), taskId);
        }
    }

    /// <summary>Name and picture of the signed-in author. Names sent by the client are never used.</summary>
    private static async Task<CommentAuthor> LoadAuthorAsync(DbConnection connection, int userId)
    {
        var author = await connection.QueryFirstOrDefaultAsync<CommentAuthor>(@"
            SELECT COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), ''),
                            NULLIF(LTRIM(RTRIM(u.Username)), ''), 'User') AS Name,
                   up.AvatarUrl
            FROM dbo.Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE u.ID = @UserId", new { UserId = userId });
        return author ?? new CommentAuthor();
    }

    private static Task<int?> GetTaskProductIdAsync(DbConnection connection, int taskId)
    {
        return connection.QueryFirstOrDefaultAsync<int?>(
            "SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0",
            new { Id = taskId });
    }

    private static async Task<int?> ResolveUserPrincipalId(DbConnection connection, int userId)
    {
        var d = connection.Dialect();
        return await connection.QueryFirstOrDefaultAsync<int?>(
            $"SELECT{d.Top("1")}Principal_ID FROM dbo.User_Principals WHERE User_ID = @UserId AND Principal_Type = 'USER' AND Is_Active = 1{d.Limit("1")}",
            new { UserId = userId });
    }

    private sealed class CommentAuthor
    {
        public string Name { get; set; } = "User";
        public string? AvatarUrl { get; set; }
    }
}
