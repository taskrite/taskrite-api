using System.Net.Mail;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.ForgotPassword.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/[controller]")]
public sealed class ForgotPasswordController : ControllerBase
{
    private readonly IForgotPasswordService _forgotPasswordService;

    public ForgotPasswordController(IForgotPasswordService forgotPasswordService)
    {
        _forgotPasswordService = forgotPasswordService;
    }

    [HttpPost("send-code")]
    public async Task<IActionResult> SendCode([FromBody] SendCodeDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _forgotPasswordService.SendCodeAsync(dto, GetClientIp(), cancellationToken);
            return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
        }
        catch (InvalidOperationException)
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Email could not be sent." });
        }
        catch (SmtpException)
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Email could not be sent." });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Something went wrong. Please try again." });
        }
    }

    [HttpPost("verify-code")]
    public async Task<IActionResult> VerifyCode([FromBody] VerifyCodeDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _forgotPasswordService.VerifyCodeAsync(dto, GetClientIp(), cancellationToken);
            return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Something went wrong. Please try again." });
        }
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _forgotPasswordService.ResetPasswordAsync(dto, GetClientIp(), cancellationToken);
            return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Password could not be updated." });
        }
    }

    private string GetClientIp()
    {
        return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private IActionResult ToErrorResult<T>(OperationResult<T> result)
    {
        return result.ErrorType switch
        {
            OperationErrorType.TooManyRequests => RateLimited(result.Message),
            OperationErrorType.Unauthorized => Unauthorized(new ApiErrorMessageDto { message = result.Message ?? "Username or password is incorrect." }),
            OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? "Forbidden" }),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? "Not found" }),
            OperationErrorType.Conflict => Conflict(new ApiErrorMessageDto { message = result.Message ?? "Conflict" }),
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? "Invalid request" }),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "Something went wrong. Please try again." })
        };
    }

    private IActionResult RateLimited(string? message)
    {
        RetryAfterHeader.SetFromMessage(Response, message);
        return StatusCode(429, new ApiErrorMessageDto { message = message ?? "Too many requests" });
    }
}
