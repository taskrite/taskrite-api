using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Common.Observability;

namespace TaskRite.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AuthController : ControllerBase
{
    private const string RefreshTokenCookieName = "taskrite_refresh_token";
    private const string LegacyRefreshTokenCookieName = "TaskRite.Refresh";
    private const string RefreshTokenCookiePath = "/api/auth";
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(7);
    private const int RegistrationsPerIdentifier = 5;
    private const int RegistrationsPerIp = 20;
    private static readonly TimeSpan RegistrationWindow = TimeSpan.FromMinutes(30);

    private readonly IAuthService _authService;
    private readonly IDistributedRateLimiter _rateLimiter;
    private readonly IWebHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly TaskRiteMetrics _metrics;
    private readonly ILogger<AuthController> _logger;
    private readonly IAuthSessionValidator? _sessions;

    public AuthController(IAuthService authService, IDistributedRateLimiter rateLimiter, IWebHostEnvironment environment, IConfiguration configuration, TaskRiteMetrics metrics, ILogger<AuthController> logger, IAuthSessionValidator? sessions = null)
    {
        _authService = authService;
        _rateLimiter = rateLimiter;
        _environment = environment;
        _configuration = configuration;
        _metrics = metrics;
        _logger = logger;
        _sessions = sessions;
    }

    [AllowAnonymous]
    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        var denied = await AdmitRegistrationAsync(request?.Email, cancellationToken);
        if (denied != null)
            return denied;

        var result = await _authService.RegisterAsync(request, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    [AllowAnonymous]
    [HttpGet("verify-email")]
    public async Task<IActionResult> VerifyEmail([FromQuery] string token, CancellationToken cancellationToken)
    {
        var result = await _authService.VerifyEmailAsync(token, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    [AllowAnonymous]
    [HttpPost("resend-verification")]
    public async Task<IActionResult> ResendVerification([FromBody] ResendVerificationRequest request, CancellationToken cancellationToken)
    {
        var result = await _authService.ResendVerificationAsync(request, GetClientIp(), cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await _authService.LoginAsync(request, GetClientIp(), cancellationToken);
        _metrics.RecordAuthAttempt(result.Succeeded ? "success" : "failure");
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    [AllowAnonymous]
    [HttpPost("verify-login-otp")]
    public async Task<IActionResult> VerifyLoginOtp([FromBody] VerifyLoginOtpRequest request, CancellationToken cancellationToken)
    {
        var result = await _authService.VerifyLoginOtpAsync(request, GetClientIp(), cancellationToken);
        if (!result.Succeeded)
            return ToErrorResult(result);
        if (result.Value == null)
            return StatusCode(500, new ErrorResponseDto { Message = "Sign-in failed." });

        SetRefreshTokenCookie(result.Value.RefreshToken);
        result.Value.RefreshToken = null;
        return Ok(result.Value);
    }

    [AllowAnonymous]
    [HttpPost("mobile/verify-login-otp")]
    public async Task<IActionResult> VerifyLoginOtpForNativeClient([FromBody] VerifyLoginOtpRequest request, CancellationToken cancellationToken)
    {
        var nativeValidation = ValidateNativePublicClientRequest();
        if (nativeValidation != null)
            return nativeValidation;

        var result = await _authService.VerifyLoginOtpAsync(request, GetClientIp(), cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    [Authorize]
    [HttpPost("verify-password")]
    public async Task<IActionResult> VerifyPassword([FromBody] VerifyPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await _authService.VerifyPasswordAsync(GetUserIdFromToken(), request, GetClientIp(), cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToVerifyPasswordErrorResult(result);
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        var originValidation = ValidateRefreshTokenMutationOrigin();
        if (originValidation != null)
            return originValidation;

        request ??= new RefreshTokenRequest();
        request.RefreshToken = ResolveRefreshToken(request);
        var result = await _authService.RefreshTokenAsync(request, GetClientIp(), cancellationToken);
        if (!result.Succeeded)
            return ToErrorResult(result);
        if (result.Value == null)
            return StatusCode(500, new ErrorResponseDto { Message = "Token refresh failed" });

        SetRefreshTokenCookie(result.Value.RefreshToken);
        result.Value.RefreshToken = null;
        return Ok(result.Value);
    }

    [AllowAnonymous]
    [HttpPost("mobile/refresh")]
    public async Task<IActionResult> RefreshTokenForNativeClient([FromBody] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        var nativeValidation = ValidateNativePublicClientRequest();
        if (nativeValidation != null)
            return nativeValidation;

        request ??= new RefreshTokenRequest();
        var result = await _authService.RefreshTokenAsync(request, GetClientIp(), cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        try
        {
            var originValidation = ValidateRefreshTokenMutationOrigin();
            if (originValidation != null)
                return originValidation;

            request ??= new RefreshTokenRequest();
            request.RefreshToken = ResolveRefreshToken(request);
            var result = await _authService.LogoutAsync(GetUserIdFromToken(), request, cancellationToken);
            if (_sessions != null)
                await _sessions.RevokeAsync(User, cancellationToken);
            ExpireRefreshTokenCookie();
            return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
        }
        catch (DbException error)
        {
            // The browser forgets its token even when the server could not record the sign-out.
            _logger.LogError("Logout failed. FailureType={FailureType}", FailureCode.Of(error));
            ExpireRefreshTokenCookie();
            return StatusCode(500, new ErrorResponseDto { Message = "Logout failed" });
        }
    }

    [AllowAnonymous]
    [HttpPost("mobile/logout")]
    public async Task<IActionResult> LogoutForNativeClient([FromBody] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        var nativeValidation = ValidateNativePublicClientRequest();
        if (nativeValidation != null)
            return nativeValidation;

        request ??= new RefreshTokenRequest();
        var result = await _authService.LogoutAsync(GetUserIdFromToken(), request, cancellationToken);
        if (_sessions != null)
            await _sessions.RevokeAsync(User, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    private BrowserSessionPolicy Browser => new(Request, _configuration, _environment);

    private int GetUserIdFromToken()
    {
        var userIdClaim = User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.NameIdentifier);
        return userIdClaim != null && int.TryParse(userIdClaim.Value, out var userId) ? userId : 0;
    }

    private string GetClientIp()
    {
        return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private async Task<IActionResult?> AdmitRegistrationAsync(string? email, CancellationToken cancellationToken)
    {
        var ip = new[] { new RateLimitDimension("ip", GetClientIp()) };
        var identifier = string.IsNullOrWhiteSpace(email) ? null : new[] { new RateLimitDimension("identifier", email) };

        // Check both budgets before spending either: a blocked address must not use up the IP budget.
        var decision = await _rateLimiter.CheckAsync(RateLimitPolicyNames.AuthRegisterIp, ip, RegistrationsPerIp, RegistrationWindow, cancellationToken);
        if (decision.IsAllowed && identifier != null)
            decision = await _rateLimiter.CheckAsync(RateLimitPolicyNames.AuthRegisterIdentifier, identifier, RegistrationsPerIdentifier, RegistrationWindow, cancellationToken);

        // The atomic reservation is authoritative even when the earlier check was allowed.
        if (decision.IsAllowed)
            decision = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthRegisterIp, ip, RegistrationsPerIp, RegistrationWindow, cancellationToken);
        if (decision.IsAllowed && identifier != null)
            decision = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthRegisterIdentifier, identifier, RegistrationsPerIdentifier, RegistrationWindow, cancellationToken);
        if (decision.IsAllowed)
            return null;

        Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString();
        return StatusCode(429, new ApiErrorMessageDto { message = $"Too many requests. Retry after {decision.RetryAfterSeconds} seconds." });
    }

    private string? ResolveRefreshToken(RefreshTokenRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.RefreshToken))
            return request.RefreshToken;
        return Request.Cookies.TryGetValue(RefreshTokenCookieName, out var cookieValue) ? cookieValue : null;
    }

    private IActionResult? ValidateRefreshTokenMutationOrigin()
        => Browser.AllowsTokenMutation() ? null : StatusCode(403, new ApiErrorMessageDto { message = "Forbidden" });

    private IActionResult? ValidateNativePublicClientRequest()
    {
        var origin = Request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin))
            return null;

        return StatusCode(403, new ApiErrorMessageDto { message = "Native auth endpoints do not accept browser-origin requests." });
    }

    private void SetRefreshTokenCookie(string? refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return;
        ExpireLegacyRefreshTokenCookies();
        Response.Cookies.Append(RefreshTokenCookieName, refreshToken, Browser.PersistentCookie(RefreshTokenCookiePath, RefreshTokenLifetime));
    }

    private void ExpireRefreshTokenCookie()
    {
        ExpireLegacyRefreshTokenCookies();
        Response.Cookies.Delete(RefreshTokenCookieName, Browser.CookieScope(RefreshTokenCookiePath));
    }

    private void ExpireLegacyRefreshTokenCookies()
    {
        var options = Browser.CookieScope("/");
        Response.Cookies.Delete(LegacyRefreshTokenCookieName, options);
        Response.Cookies.Delete(RefreshTokenCookieName, options);
    }

    private IActionResult ToErrorResult<T>(OperationResult<T> result)
    {
        return result.ErrorType switch
        {
            OperationErrorType.TooManyRequests => RateLimited(result.Message, new ApiErrorMessageDto { message = result.Message ?? "Too many requests" }),
            OperationErrorType.Unauthorized => Unauthorized(new ApiErrorMessageDto { message = result.Message ?? "Unauthorized" }),
            OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? "Forbidden" }),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? "Not found" }),
            OperationErrorType.ServiceUnavailable => StatusCode(503, new ApiErrorMessageDto { message = result.Message ?? "Service temporarily unavailable" }),
            OperationErrorType.Conflict => Conflict(new ApiErrorMessageDto { message = result.Message ?? "Conflict" }),
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? "Invalid request" }),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "Server error" })
        };
    }

    private IActionResult ToVerifyPasswordErrorResult<T>(OperationResult<T> result)
    {
        return result.ErrorType switch
        {
            OperationErrorType.TooManyRequests => RateLimited(result.Message, new MessageWithSuccessDto { message = result.Message ?? "Too many requests", success = false }),
            OperationErrorType.Unauthorized => Unauthorized(new MessageWithSuccessDto { message = result.Message ?? "Unauthorized", success = false }),
            OperationErrorType.Validation => BadRequest(new MessageWithSuccessDto { message = result.Message ?? "Invalid request", success = false }),
            OperationErrorType.Forbidden => StatusCode(403, new MessageWithSuccessDto { message = result.Message ?? "Forbidden", success = false }),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "Server error" })
        };
    }

    private IActionResult RateLimited(string? message, object body)
    {
        RetryAfterHeader.SetFromMessage(Response, message);
        return StatusCode(429, body);
    }
}
