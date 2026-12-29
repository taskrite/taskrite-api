using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

/// <summary>Effective rights of the signed-in user on a task, or on the tasks of a product.</summary>
public interface ITaskEffectivePermissionsService
{
    /// <returns>NotFound when the task is not active, Forbidden when the user cannot read its product.</returns>
    Task<OperationResult<TaskEffectivePermissionsDto>> GetTaskAsync(int taskId, int userId, CancellationToken cancellationToken = default);

    /// <returns>Forbidden when the user cannot read the product's tasks.</returns>
    Task<OperationResult<ProductTaskEffectivePermissionsDto>> GetProductAsync(int productId, int userId, CancellationToken cancellationToken = default);
}
