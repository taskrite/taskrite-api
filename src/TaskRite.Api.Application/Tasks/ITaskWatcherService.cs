using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

/// <summary>Who follows a task.</summary>
public interface ITaskWatcherService
{
    Task<OperationResult<TaskWatchersDto>> GetWatchersAsync(int taskId, int userId);
    Task<OperationResult<TaskWatchersDto>> SetWatchingAsync(int taskId, int userId, bool watching);
}
