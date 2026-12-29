using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskOrderingService
{
    Task<OperationResult<TaskOrderChangedDto>> ReorderAsync(int userId, ReorderTasksRequest? request, CancellationToken cancellationToken = default);
}
