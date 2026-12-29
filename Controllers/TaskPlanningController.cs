using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Controllers;

/// <summary>Business-analysis planning endpoints: work type and epic, acceptance criteria, estimates,
/// links between tasks, watchers, column WIP limits and sprint review/retrospective notes.</summary>
[ApiController]
[TypeFilter(typeof(TaskConcurrencyCapabilityFilter))]
[Route("api/tasks")]
[Authorize]
public sealed class TaskPlanningController(
    ITaskPlanningService planning,
    ITaskLinkService links,
    ITaskWatcherService watchers) : ControllerBase
{
    [HttpPut("{id:int}/planning")]
    public async Task<IActionResult> UpdatePlanning(int id, [FromBody] UpdateTaskPlanningRequest? request)
        => ToResult(await planning.UpdatePlanningAsync(id, User.GetUserId(), request));

    [HttpGet("{id:int}/dependencies")]
    public async Task<IActionResult> GetDependencies(int id)
        => ToResult(await links.GetDependenciesAsync(id, User.GetUserId()));

    [HttpPost("{id:int}/dependencies")]
    public async Task<IActionResult> AddDependency(int id, [FromBody] AddTaskDependencyRequest? request)
        => ToResult(await links.AddDependencyAsync(id, User.GetUserId(), request));

    [HttpDelete("{id:int}/dependencies/{blockingTaskId:int}")]
    public async Task<IActionResult> RemoveDependency(int id, int blockingTaskId)
        => ToResult(await links.RemoveDependencyAsync(id, blockingTaskId, User.GetUserId()));

    [HttpPost("{id:int}/relations")]
    public async Task<IActionResult> AddRelation(int id, [FromBody] AddTaskRelationRequest? request)
        => ToResult(await links.AddRelationAsync(id, User.GetUserId(), request));

    [HttpDelete("{id:int}/relations/{relatedTaskId:int}")]
    public async Task<IActionResult> RemoveRelation(int id, int relatedTaskId)
        => ToResult(await links.RemoveRelationAsync(id, relatedTaskId, User.GetUserId()));

    [HttpGet("{id:int}/watchers")]
    public async Task<IActionResult> GetWatchers(int id)
        => ToResult(await watchers.GetWatchersAsync(id, User.GetUserId()));

    [HttpPut("{id:int}/watchers/me")]
    public async Task<IActionResult> Watch(int id)
        => ToResult(await watchers.SetWatchingAsync(id, User.GetUserId(), watching: true));

    [HttpDelete("{id:int}/watchers/me")]
    public async Task<IActionResult> Unwatch(int id)
        => ToResult(await watchers.SetWatchingAsync(id, User.GetUserId(), watching: false));

    [HttpPut("columns/{columnId:int}/wip-limit")]
    public async Task<IActionResult> UpdateWipLimit(int columnId, [FromBody] UpdateColumnWipLimitRequest? request)
        => ToResult(await planning.UpdateWipLimitAsync(columnId, User.GetUserId(), request));

    [HttpPut("sprints/{sprintId:int}/notes")]
    public async Task<IActionResult> UpdateSprintNotes(int sprintId, [FromBody] UpdateSprintNotesRequest? request)
        => ToResult(await planning.UpdateSprintNotesAsync(sprintId, User.GetUserId(), request));

    private IActionResult ToResult<T>(OperationResult<T> result)
    {
        if (result.Succeeded)
            return Ok(result.Value);
        return result.ErrorType switch
        {
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? "Invalid request" }),
            OperationErrorType.Unauthorized => StatusCode(401, new ApiErrorMessageDto { message = result.Message ?? "Invalid token" }),
            OperationErrorType.Forbidden => Forbid(),
            OperationErrorType.NotFound => NotFound(),
            OperationErrorType.Conflict => Conflict(new TaskOperationErrorDto { message = result.Message, reloadRequired = true, code = result.Code }),
            OperationErrorType.PreconditionRequired => StatusCode(428, new TaskOperationErrorDto { message = result.Message, reloadRequired = true, code = result.Code }),
            OperationErrorType.ServiceUnavailable => StatusCode(503, new { message = "Task concurrency capability unavailable." }),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "The operation could not be completed" })
        };
    }
}
