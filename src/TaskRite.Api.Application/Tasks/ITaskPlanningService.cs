using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using ProductColumnDto = TaskRite.Api.Application.ProductColumns.Models.ProductColumnDto;

namespace TaskRite.Api.Application.Tasks;

/// <summary>Business-analysis planning: work type, epic, acceptance criteria, estimates, WIP limits and sprint notes.</summary>
public interface ITaskPlanningService
{
    Task<OperationResult<TaskDetailResponseDto>> UpdatePlanningAsync(int taskId, int userId, UpdateTaskPlanningRequest? request);
    Task<OperationResult<ProductColumnDto>> UpdateWipLimitAsync(int columnId, int userId, UpdateColumnWipLimitRequest? request);
    Task<OperationResult<TaskSprintDto>> UpdateSprintNotesAsync(int sprintId, int userId, UpdateSprintNotesRequest? request);
}
