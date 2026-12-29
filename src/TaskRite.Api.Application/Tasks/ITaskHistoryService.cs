using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskHistoryService
{
    Task<OperationResult<IReadOnlyList<TaskHistoryDto>>> GetHistoryAsync(int taskId, int userId);
}
