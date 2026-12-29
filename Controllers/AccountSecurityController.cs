using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Controllers;

/// <summary>
/// Self-service account security for the signed-in user: change the own password and list / end the own
/// sessions. Every action is limited to the caller's user id from the access token; no other user is addressable.
/// </summary>
[Authorize]
[ApiController]
[Route("api/account/security")]
public class AccountSecurityController : ControllerBase
{
    private readonly IAccountSecurityService _service;

    public AccountSecurityController(IAccountSecurityService service)
    {
        _service = service;
    }

    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.ChangePasswordAsync(CurrentUserId(), request, ClientIp(), cancellationToken);
            return result.Succeeded ? Ok(result.Value) : Error(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Password could not be changed right now." });
        }
    }

    [HttpGet("sessions")]
    public async Task<IActionResult> ListSessions(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.ListSessionsAsync(CurrentUserId(), CurrentSession(), cancellationToken);
            return result.Succeeded ? Ok(result.Value) : Error(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Sessions could not be loaded right now." });
        }
    }

    [HttpDelete("sessions/{sessionId:guid}")]
    public async Task<IActionResult> RevokeSession(Guid sessionId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.RevokeSessionAsync(CurrentUserId(), sessionId, CurrentSession(), cancellationToken);
            return result.Succeeded ? Ok(result.Value) : Error(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Session could not be closed right now." });
        }
    }

    [HttpPost("sessions/revoke-others")]
    public async Task<IActionResult> RevokeOtherSessions(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.RevokeOtherSessionsAsync(CurrentUserId(), CurrentSession(), cancellationToken);
            return result.Succeeded ? Ok(result.Value) : Error(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Sessions could not be closed right now." });
        }
    }

    private int CurrentUserId()
        => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : 0;

    private Guid? CurrentSession()
        => Guid.TryParse(User.FindFirstValue("sid"), out var session) && session != Guid.Empty ? session : null;

    private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private IActionResult Error<T>(OperationResult<T> result)
    {
        var body = new ApiErrorMessageDto { message = result.Message ?? "The operation could not be completed." };
        return result.ErrorType switch
        {
            OperationErrorType.TooManyRequests => RateLimited(result.Message, body),
            OperationErrorType.Unauthorized => Unauthorized(body),
            OperationErrorType.Validation => BadRequest(body),
            OperationErrorType.NotFound => NotFound(body),
            OperationErrorType.Conflict => Conflict(body),
            OperationErrorType.Forbidden => StatusCode(403, body),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "Server error" }),
        };
    }

    private IActionResult RateLimited(string? message, object body)
    {
        RetryAfterHeader.SetFromMessage(Response, message);
        return StatusCode(429, body);
    }
}
