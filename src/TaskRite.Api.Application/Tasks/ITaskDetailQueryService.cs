using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskDetailQueryService
{
    Task<OperationResult<TaskDetailResponseDto>> GetTaskAsync(int taskId, int userId);
}
