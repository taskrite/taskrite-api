using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskSprintAssignmentService
{
    Task<OperationResult<SuccessResponseDto>> UpdateTaskSprintsAsync(
        int taskId,
        int userId,
        UpdateTaskSprintsRequest request);

    Task<OperationResult<SuccessResponseDto>> UpdateTaskSprintAsync(
        int taskId,
        int userId,
        UpdateTaskSprintRequest request);
}
