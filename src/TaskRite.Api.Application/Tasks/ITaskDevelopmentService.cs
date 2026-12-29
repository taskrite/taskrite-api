using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskDevelopmentService
{
    Task<OperationResult<IReadOnlyList<TaskGitCommitDto>>> GetGitCommitsAsync(int taskId, int userId);
    Task<OperationResult<CreateTaskBranchResponseDto>> CreateBranchAsync(CreateTaskBranchRequest request, int userId);
}
