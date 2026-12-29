using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Tasks;

namespace TaskRite.Api.Controllers;

[ApiController, Authorize, Route("api/tasks")]
public sealed class TaskEffectivePermissionsController(ITaskEffectivePermissionsService permissions) : ControllerBase
{
    private int UserId => User.GetUserId();

    [HttpGet("{taskId:int}/permissions")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetTaskPermissions(int taskId, CancellationToken cancellationToken)
    {
        if (UserId <= 0)
            return Unauthorized();
        return ToActionResult(await permissions.GetTaskAsync(taskId, UserId, cancellationToken));
    }

    [HttpGet("permissions")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetProductPermissions([FromQuery] int productId, CancellationToken cancellationToken)
    {
        if (UserId <= 0)
            return Unauthorized();
        return ToActionResult(await permissions.GetProductAsync(productId, UserId, cancellationToken));
    }

    private IActionResult ToActionResult<T>(OperationResult<T> result)
    {
        if (result.Succeeded)
            return Ok(result.Value);
        return result.ErrorType switch
        {
            OperationErrorType.NotFound => NotFound(),
            OperationErrorType.Forbidden => Forbid(),
            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }
}
