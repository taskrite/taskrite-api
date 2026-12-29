using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

/// <summary>Named board and backlog filter sets, private or shared with the product.</summary>
public interface ITaskSavedViewService
{
    Task<OperationResult<TaskSavedViewListDto>> ListAsync(int productId, string? scope, int userId);
    Task<OperationResult<TaskSavedViewListDto>> CreateAsync(CreateTaskSavedViewRequest? request, int userId);
    Task<OperationResult<TaskSavedViewListDto>> DeleteAsync(int viewId, int userId);
}
