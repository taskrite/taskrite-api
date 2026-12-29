using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskCommandService
{
    Task<OperationResult<CreateSubTaskResponseDto>> CreateTaskAsync(CreateTaskRequest request, int userId);
    Task<OperationResult<SuccessResponseDto>> UpdateTaskAsync(int taskId, UpdateTaskRequest request, int userId);
    Task<OperationResult<SuccessResponseDto>> DeleteTaskAsync(int taskId, int userId);
    Task<OperationResult<SuccessResponseDto>> DeleteTaskAsync(int taskId, int userId, string? expectedRevision)
        => expectedRevision is null ? DeleteTaskAsync(taskId, userId) : Task.FromResult(OperationResult<SuccessResponseDto>.ServiceUnavailable("Conditional delete is unsupported."));
}
