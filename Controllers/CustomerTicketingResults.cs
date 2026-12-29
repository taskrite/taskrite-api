using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Controllers;

/// <summary>
/// HTTP answers of the customer ticketing endpoints. Clients expect <c>{ message }</c> bodies here instead of the
/// problem details that <c>ApiResultMapper</c> writes.
/// </summary>
internal static class CustomerTicketingResults
{
    public static IActionResult ToTicketingResult<T>(this ControllerBase controller, OperationResult<T> result)
        => result.Succeeded ? controller.Ok(result.Value) : controller.ToTicketingError(result);

    public static IActionResult ToTicketingError<T>(this ControllerBase controller, OperationResult<T> result) => result.ErrorType switch
    {
        OperationErrorType.Unauthorized => controller.Unauthorized(),
        OperationErrorType.Forbidden => controller.Forbid(),
        OperationErrorType.NotFound => controller.NotFound(new { message = result.Message }),
        OperationErrorType.Validation => controller.BadRequest(new { message = result.Message }),
        _ => controller.BadRequest(new { message = result.Message ?? "Request failed" })
    };
}
