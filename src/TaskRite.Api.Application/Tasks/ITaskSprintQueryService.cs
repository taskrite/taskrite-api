using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskSprintQueryService
{
    Task<OperationResult<TaskPagedResult<TaskSprintDto>>> GetSprintsAsync(int productId, int page, int pageSize, int userId);
}
