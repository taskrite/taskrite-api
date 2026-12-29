using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskSubTaskService
{
    Task<OperationResult<IReadOnlyList<TaskSubTaskResult>>> ListAsync(int taskId, int userId);

    Task<OperationResult<CreateTaskSubTaskResult>> CreateAsync(int taskId, int userId, AddSubTaskRequest request);

    Task<OperationResult> UpdateAsync(int taskId, int subTaskId, int userId, UpdateSubTaskRequest request);

    Task<OperationResult> DeleteAsync(int taskId, int subTaskId, int userId);
}

public sealed class TaskSubTaskResult
{
    public int Id { get; set; }
    public int? TaskId { get; set; }
    public string Title { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public string Assignee { get; set; } = string.Empty;
    public int? AssigneeId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public sealed class CreateTaskSubTaskResult
{
    public int Id { get; set; }
}
