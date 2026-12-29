using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

/// <summary>Links between tasks of one product. Every call answers with all links of the task.</summary>
public interface ITaskLinkService
{
    Task<OperationResult<TaskDependenciesDto>> GetDependenciesAsync(int taskId, int userId);
    Task<OperationResult<TaskDependenciesDto>> AddDependencyAsync(int taskId, int userId, AddTaskDependencyRequest? request);
    Task<OperationResult<TaskDependenciesDto>> RemoveDependencyAsync(int taskId, int blockingTaskId, int userId);
    Task<OperationResult<TaskDependenciesDto>> AddRelationAsync(int taskId, int userId, AddTaskRelationRequest? request);
    Task<OperationResult<TaskDependenciesDto>> RemoveRelationAsync(int taskId, int relatedTaskId, int userId);
}
