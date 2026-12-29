using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.SupportTickets;

namespace TaskRite.Api.Controllers;

[ApiController, Authorize, Route("api/products/{productId:int}/tickets")]
public sealed class InteractiveTicketPermissionsController(IInteractiveTicketPermissionsService permissions) : ControllerBase
{
    [HttpGet("{ticketId:int}/permissions")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetPermissions(int productId, int ticketId, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        if (userId <= 0)
            return Unauthorized();

        var result = await permissions.GetAsync(productId, ticketId, userId, cancellationToken);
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
