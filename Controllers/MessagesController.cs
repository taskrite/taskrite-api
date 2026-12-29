using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Messages;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class MessagesController(IMessageService messageService) : ControllerBase, IAsyncActionFilter
{
    private const string GenericFailure = "Something went wrong. Please try again.";

    // Administrator and normal-user numeric IDs may overlap; notification ownership uses the normal-user realm.
    [NonAction]
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.HttpContext.User.IsInRole("system_admin"))
        {
            context.Result = new ForbidResult();
            return;
        }
        await next();
    }

    // GET /api/messages/user/{userId}
    [HttpGet("user/{userId}")]
    public Task<IActionResult> GetUserMessages(
        int userId,
        [FromQuery] bool? unreadOnly = false,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
        => RespondAsync(() => messageService.GetUserMessagesAsync(userId, unreadOnly == true, limit, cancellationToken), GenericFailure);

    // GET /api/messages/unread-count/{userId}
    [HttpGet("unread-count/{userId}")]
    public Task<IActionResult> GetUnreadCount(int userId, CancellationToken cancellationToken = default)
        => RespondAsync(() => messageService.GetUnreadCountAsync(userId, cancellationToken), GenericFailure);

    // PUT /api/messages/{id}/mark-read
    [HttpPut("{id}/mark-read")]
    public Task<IActionResult> MarkAsRead(int id, CancellationToken cancellationToken = default)
        => RespondAsync(() => messageService.MarkAsReadAsync(id, cancellationToken), GenericFailure);

    // PUT /api/messages/mark-all-read/{userId}
    [HttpPut("mark-all-read/{userId}")]
    public Task<IActionResult> MarkAllAsRead(int userId, CancellationToken cancellationToken = default)
        => RespondAsync(() => messageService.MarkAllAsReadAsync(userId, cancellationToken), "Failed to mark all messages as read");

    // DELETE /api/messages/{id}
    [HttpDelete("{id}")]
    public Task<IActionResult> DeleteMessage(int id, CancellationToken cancellationToken = default)
        => RespondAsync(() => messageService.DeleteAsync(id, cancellationToken), "Failed to delete message");

    private async Task<IActionResult> RespondAsync<T>(Func<Task<OperationResult<T>>> operation, string failureMessage)
    {
        try
        {
            var result = await operation();
            return result.Succeeded ? Ok(result.Value) : ToErrorResult(result, failureMessage);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = failureMessage });
        }
    }

    private IActionResult ToErrorResult<T>(OperationResult<T> result, string fallbackMessage)
    {
        return result.ErrorType switch
        {
            OperationErrorType.Unauthorized => Unauthorized(new ErrorBodyDto { error = result.Message ?? "Invalid token." }),
            OperationErrorType.Forbidden => Forbid(),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? "Message not found" }),
            OperationErrorType.Validation => BadRequest(new ErrorBodyDto { error = result.Message ?? "Invalid request." }),
            _ => StatusCode(500, new ErrorResponseDto { Message = fallbackMessage })
        };
    }
}


