using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Admin;
using TaskRite.Api.Application.Admin.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/admin/auth")]
public sealed class AdminAuthController : ControllerBase
{
    private const string RefreshTokenCookieName = "taskrite_admin_refresh_token";
    private const string RefreshTokenCookiePath = "/api/admin/auth";
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(14);

    private readonly ISystemAdminAuthService _authService;
    private readonly IWebHostEnvironment _environment;
    private readonly IConfiguration _configuration;

    public AdminAuthController(ISystemAdminAuthService authService, IWebHostEnvironment environment, IConfiguration configuration)
    {
        _authService = authService;
        _environment = environment;
        _configuration = configuration;
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] SystemAdminLoginRequest request, CancellationToken cancellationToken)
    {
        var result = await _authService.LoginAsync(request, GetClientIp(), cancellationToken);
        if (!result.Succeeded || result.Value == null)
            return ToErrorResult(result);

        SetRefreshTokenCookie(result.Value.RefreshToken);
        return Ok(result.Value);
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] SystemAdminRefreshRequest? request, CancellationToken cancellationToken)
    {
        var originValidation = ValidateRefreshTokenMutationOrigin();
        if (originValidation != null)
            return originValidation;

        request ??= new SystemAdminRefreshRequest();
        request.RefreshToken = ResolveRefreshToken(request);

        var result = await _authService.RefreshAsync(request, GetClientIp(), cancellationToken);
        if (!result.Succeeded || result.Value == null)
            return ToErrorResult(result);

        SetRefreshTokenCookie(result.Value.RefreshToken);
        return Ok(result.Value);
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] SystemAdminRefreshRequest? request, CancellationToken cancellationToken)
    {
        var originValidation = ValidateRefreshTokenMutationOrigin();
        if (originValidation != null)
            return originValidation;

        request ??= new SystemAdminRefreshRequest();
        request.RefreshToken = ResolveRefreshToken(request);

        var result = await _authService.LogoutAsync(request, cancellationToken);
        ExpireRefreshTokenCookie();
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    private BrowserSessionPolicy Browser => new(Request, _configuration, _environment);

    private string GetClientIp()
    {
        return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private string? ResolveRefreshToken(SystemAdminRefreshRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.RefreshToken))
            return request.RefreshToken;
        return Request.Cookies.TryGetValue(RefreshTokenCookieName, out var cookieValue) ? cookieValue : null;
    }

    private IActionResult? ValidateRefreshTokenMutationOrigin()
        => Browser.AllowsTokenMutation() ? null : StatusCode(403, new ApiErrorMessageDto { message = "Forbidden" });

    private void SetRefreshTokenCookie(string? refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return;
        Response.Cookies.Append(RefreshTokenCookieName, refreshToken, Browser.PersistentCookie(RefreshTokenCookiePath, RefreshTokenLifetime));
    }

    private void ExpireRefreshTokenCookie()
    {
        Response.Cookies.Delete(RefreshTokenCookieName, Browser.CookieScope(RefreshTokenCookiePath));
    }

    private IActionResult ToErrorResult<T>(OperationResult<T> result)
    {
        return result.ErrorType switch
        {
            OperationErrorType.TooManyRequests => RateLimited(result.Message),
            OperationErrorType.Unauthorized => Unauthorized(new ApiErrorMessageDto { message = result.Message ?? "Unauthorized" }),
            OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? "Forbidden" }),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? "Not found" }),
            OperationErrorType.Conflict => Conflict(new ApiErrorMessageDto { message = result.Message ?? "Conflict" }),
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? "Invalid request" }),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "Server error" })
        };
    }

    private IActionResult RateLimited(string? message)
    {
        RetryAfterHeader.SetFromMessage(Response, message);
        return StatusCode(429, new ApiErrorMessageDto { message = message ?? "Too many requests" });
    }
}
