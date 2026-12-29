using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Dashboard;
using TaskRite.Api.Application.Dashboard.Models;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class DashboardController : ControllerBase
{
    private readonly IDashboardService _dashboardService;

    public DashboardController(IDashboardService dashboardService)
    {
        _dashboardService = dashboardService;
    }

    [HttpGet]
    public async Task<IActionResult> GetDashboardStats([FromQuery] int productId, [FromQuery] int? departmentId = null, [FromQuery] string period = "week", CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _dashboardService.GetStatsAsync(productId, cancellationToken, new DashboardQuery { DepartmentId = departmentId, Period = period });
            if (!result.Succeeded)
            {
                return result.ErrorType switch
                {
                    OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? "Product ID is required" }),
                    OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? "You do not have access to this product" }),
                    OperationErrorType.Unauthorized => Unauthorized(new ApiErrorMessageDto { message = result.Message ?? "Invalid token" }),
                    _ => StatusCode(500, new ErrorResponseDto { Message = "Could not load dashboard data" })
                };
            }

            return Ok(result.Value);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "Could not load dashboard data"
            });
        }
    }

    [HttpGet("context")]
    public async Task<IActionResult> GetDashboardContext([FromQuery] int productId, CancellationToken cancellationToken, [FromQuery] int? departmentId = null)
    {
        var result = await _dashboardService.GetContextAsync(productId, cancellationToken, departmentId);
        if (result.Succeeded)
            return Ok(result.Value);
        return ToErrorResult(result, "Dashboard context could not be loaded");
    }

    [HttpGet("preferences")]
    public async Task<IActionResult> GetDashboardPreferences([FromQuery] int productId, CancellationToken cancellationToken, [FromQuery] int? departmentId = null)
    {
        var result = await _dashboardService.GetContextAsync(productId, cancellationToken, departmentId);
        if (result.Succeeded)
            return Ok(result.Value?.Layout);
        return ToErrorResult(result, "Dashboard layout could not be loaded");
    }

    [HttpPut("preferences")]
    public async Task<IActionResult> SaveDashboardPreferences([FromQuery] int productId, [FromBody] SaveDashboardLayoutRequest request, CancellationToken cancellationToken)
    {
        var result = await _dashboardService.SaveLayoutAsync(productId, request, cancellationToken);
        if (result.Succeeded)
            return Ok(result.Value);
        return ToErrorResult(result, "Dashboard layout could not be saved");
    }

    [HttpPost("preferences/reset")]
    public async Task<IActionResult> ResetDashboardPreferences([FromQuery] int productId, [FromQuery] string? departmentCategoryCode, CancellationToken cancellationToken, [FromQuery] int? departmentId = null)
    {
        var result = await _dashboardService.ResetLayoutAsync(productId, departmentCategoryCode, cancellationToken, departmentId);
        if (result.Succeeded)
            return Ok(result.Value);
        return ToErrorResult(result, "Dashboard layout could not be reset");
    }

    private IActionResult ToErrorResult<T>(OperationResult<T> result, string fallbackMessage)
    {
        return result.ErrorType switch
        {
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.Unauthorized => Unauthorized(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.Conflict => Conflict(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            _ => StatusCode(500, new ErrorResponseDto { Message = fallbackMessage })
        };
    }
}

