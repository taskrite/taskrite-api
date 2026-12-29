using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskListQueryService
{
    Task<OperationResult<TaskPagedResult<TaskSummaryDto>>> GetSummaryAsync(int productId, bool currentSprintOnly,
        int? sprintId, int page, int pageSize, int userId, CancellationToken cancellationToken = default)
        => Task.FromResult(OperationResult<TaskPagedResult<TaskSummaryDto>>.Validation("Summary unavailable."));

    Task<OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>> SearchTasksAsync(
        int productId, string query, int limit, int userId)
        => Task.FromResult(OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>.Validation("Search is unavailable."));

    Task<OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>> GetTasksAsync(
        int productId,
        bool currentSprintOnly,
        int userId);

    Task<OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>> GetTasksBySprintAsync(
        int sprintId,
        int productId,
        int page,
        int pageSize,
        int userId);
}
