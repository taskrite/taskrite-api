using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskFieldMutationService
{
    Task<OperationResult<SuccessResponseDto>> UpdateColumnAsync(
        int taskId,
        int userId,
        UpdateTaskColumnRequest? request);

    Task<OperationResult<SuccessResponseDto>> UpdateAssigneeAsync(
        int taskId,
        int userId,
        UpdateTaskAssigneeRequest? request);
}
