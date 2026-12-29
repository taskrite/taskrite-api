using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskCommentService
{
    Task<OperationResult<TaskCommentCreateResult>> AddCommentAsync(int taskId, int userId, AddCommentRequest request);

    Task<OperationResult> DeleteCommentAsync(int taskId, int commentId, int userId);
}

public sealed class TaskCommentCreateResult
{
    public int Id { get; set; }
    public string Author { get; set; } = string.Empty;
    public int? AuthorId { get; set; }
    public string AuthorType { get; set; } = "USER";
    public int AuthorUserId { get; set; }
    public string Text { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string? AvatarUrl { get; set; }
    public string? ProfileImageUrl { get; set; }
}
