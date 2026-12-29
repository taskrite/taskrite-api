using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Controllers;

/// <summary>Saved board and backlog filter sets.</summary>
[ApiController]
[Route("api/tasks/views")]
[Authorize]
public sealed class TaskSavedViewsController(ITaskSavedViewService views) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int productId, [FromQuery] string? scope)
        => ToResult(await views.ListAsync(productId, scope, User.GetUserId()));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateTaskSavedViewRequest? request)
        => ToResult(await views.CreateAsync(request, User.GetUserId()));

    [HttpDelete("{viewId:int}")]
    public async Task<IActionResult> Delete(int viewId)
        => ToResult(await views.DeleteAsync(viewId, User.GetUserId()));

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
            OperationErrorType.ServiceUnavailable => StatusCode(503, new ApiErrorMessageDto { message = result.Message ?? "Service unavailable" }),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "The operation could not be completed" }),
        };
    }
}
