using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskSprintCommandService
{
    Task<OperationResult<CreateSprintResult>> CreateSprintAsync(CreateSprintRequest request, int userId);

    Task<OperationResult<SprintScheduleResult>> UpdateScheduleAsync(int sprintId, UpdateSprintScheduleRequest request, int userId);

    Task<OperationResult> ActivateSprintAsync(int sprintId, int userId);

    Task<OperationResult> CompleteSprintAsync(int sprintId, CompleteSprintRequest? request, int userId);
}

public sealed class CreateSprintResult
{
    public int Id { get; set; }
    public string Message { get; set; } = string.Empty;
}
