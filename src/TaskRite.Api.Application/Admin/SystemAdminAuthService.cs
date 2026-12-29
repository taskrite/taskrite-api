using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Admin.Models;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;

namespace TaskRite.Api.Application.Admin;

public sealed class SystemAdminAuthService : ISystemAdminAuthService
{
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(14);
    private readonly ISystemAdminAuthRepository _repository;
    private readonly IAuthTokenService _tokenService;
    private readonly IDistributedRateLimiter _rateLimiter;
    private readonly IAdminMfaService _mfaService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<SystemAdminAuthService> _logger;

    public SystemAdminAuthService(
        ISystemAdminAuthRepository repository,
        IAuthTokenService tokenService,
        IDistributedRateLimiter rateLimiter,
        IAdminMfaService mfaService,
        IConfiguration configuration,
        ILogger<SystemAdminAuthService> logger)
    {
        _repository = repository;
        _tokenService = tokenService;
        _rateLimiter = rateLimiter;
        _mfaService = mfaService;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<OperationResult<SystemAdminAuthResponse>> LoginAsync(SystemAdminLoginRequest request, string ip, CancellationToken cancellationToken = default)
    {
        request.Normalize();
        if (string.IsNullOrWhiteSpace(request.UsernameOrEmail) || string.IsNullOrWhiteSpace(request.Password))
        {
            return OperationResult<SystemAdminAuthResponse>.Validation("Username or email and password are required.");
        }

        var maxAttempts = Math.Clamp(_configuration.GetValue("AdminAuth:RateLimit:MaxAttempts", 5), 1, 50);
        var windowMinutes = Math.Clamp(_configuration.GetValue("AdminAuth:RateLimit:WindowMinutes", 15), 1, 120);
        var identifierDimensions = new[] { new RateLimitDimension("identifier", request.UsernameOrEmail) };
        var ipDimensions = new[] { new RateLimitDimension("ip", ip) };
        var identifierLimit = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AdminLoginIdentifier, identifierDimensions, maxAttempts, TimeSpan.FromMinutes(windowMinutes), cancellationToken);
        var ipLimit = identifierLimit.IsAllowed
            ? await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AdminLoginIp, ipDimensions, maxAttempts * 2, TimeSpan.FromMinutes(windowMinutes), cancellationToken)
            : identifierLimit;
        if (!identifierLimit.IsAllowed || !ipLimit.IsAllowed)
        {
            var retryAfterSeconds = identifierLimit.IsAllowed ? ipLimit.RetryAfterSeconds : identifierLimit.RetryAfterSeconds;
            _logger.LogWarning("AdminLoginRateLimited Ip={Ip} IdentifierHash={IdentifierHash}", ip, HashRateLimitValue(request.UsernameOrEmail));
            return OperationResult<SystemAdminAuthResponse>.TooManyRequests($"Too many admin login attempts. Retry after {retryAfterSeconds} seconds.");
        }

        var pairLimit = await _rateLimiter.ConsumeAsync("admin.login.pair", identifierDimensions.Concat(ipDimensions), maxAttempts, TimeSpan.FromMinutes(windowMinutes), cancellationToken);
        if (!pairLimit.IsAllowed)
            return OperationResult<SystemAdminAuthResponse>.TooManyRequests($"Too many admin login attempts. Retry after {pairLimit.RetryAfterSeconds} seconds.");
        var admin = await _repository.GetByUsernameOrEmailAsync(request.UsernameOrEmail, cancellationToken);
        if (admin != null)
        {
            var accountLimit = await AuthAttemptBudget.AccountAsync(_rateLimiter, "admin.login", admin.Id, maxAttempts, TimeSpan.FromMinutes(windowMinutes), cancellationToken);
            if (!accountLimit.IsAllowed)
                return OperationResult<SystemAdminAuthResponse>.TooManyRequests($"Too many admin login attempts. Retry after {accountLimit.RetryAfterSeconds} seconds.");
        }
        if (admin == null || !admin.IsActive)
        {
            _logger.LogWarning("AdminLoginFailed Reason={Reason} Ip={Ip} IdentifierHash={IdentifierHash}", "not_found_or_inactive", ip, HashRateLimitValue(request.UsernameOrEmail));
            return InvalidCredentials();
        }

        if (!PasswordHasher.VerifyPassword(request.Password, admin.PasswordHash, out _))
        {
            _logger.LogWarning("AdminLoginFailed Reason={Reason} AdminId={AdminId} Ip={Ip}", "password", admin.Id, ip);
            return InvalidCredentials();
        }

        if (IsMfaRequired(admin))
        {
            if (!_mfaService.IsConfigured(admin) || !_mfaService.VerifyTotp(admin, request.MfaCode))
            {
                _logger.LogWarning("AdminLoginFailed Reason={Reason} AdminId={AdminId} Ip={Ip}", "mfa", admin.Id, ip);
                return InvalidCredentials();
            }
        }

        var refreshToken = _tokenService.GenerateRefreshToken();
        await _repository.CreateRefreshTokenAsync(admin.Id, HashRefreshToken(refreshToken), DateTime.UtcNow.Add(RefreshTokenLifetime), ip, cancellationToken);
        await _repository.UpdateLastLoginAsync(admin.Id, ip, cancellationToken);
        _logger.LogInformation("AdminLoginSucceeded AdminId={AdminId} Ip={Ip}", admin.Id, ip);

        return OperationResult<SystemAdminAuthResponse>.Success(BuildResponse(admin, refreshToken));
    }

    public async Task<OperationResult<SystemAdminAuthResponse>> RefreshAsync(SystemAdminRefreshRequest request, string ip, CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return OperationResult<SystemAdminAuthResponse>.Unauthorized("Admin session expired.");
        }

        var rateLimit = await _rateLimiter.ConsumeAsync(
            RateLimitPolicyNames.AdminRefreshIp,
            new[] { new RateLimitDimension("ip", ip) },
            60,
            TimeSpan.FromMinutes(1),
            cancellationToken);
        if (!rateLimit.IsAllowed)
        {
            return OperationResult<SystemAdminAuthResponse>.TooManyRequests($"Too many admin refresh requests. Retry after {rateLimit.RetryAfterSeconds} seconds.");
        }

        var newRefreshToken = _tokenService.GenerateRefreshToken();
        var admin = await _repository.RotateRefreshTokenAsync(HashRefreshToken(request.RefreshToken), HashRefreshToken(newRefreshToken), DateTime.UtcNow.Add(RefreshTokenLifetime), ip, cancellationToken);
        if (admin == null || !admin.IsActive)
        {
            return OperationResult<SystemAdminAuthResponse>.Unauthorized("Admin session expired.");
        }

        if (IsMfaRequired(admin) && !_mfaService.IsConfigured(admin))
        {
            await _repository.RevokeAllRefreshTokensAsync(admin.Id, cancellationToken);
            _logger.LogWarning("AdminRefreshRevokedMissingMfa AdminId={AdminId} Ip={Ip}", admin.Id, ip);
            return OperationResult<SystemAdminAuthResponse>.Unauthorized("Admin session expired.");
        }

        return OperationResult<SystemAdminAuthResponse>.Success(BuildResponse(admin, newRefreshToken));
    }

    public async Task<OperationResult<bool>> LogoutAsync(SystemAdminRefreshRequest request, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            await _repository.RevokeRefreshTokenAsync(HashRefreshToken(request.RefreshToken), cancellationToken);
        }

        return OperationResult<bool>.Success(true);
    }

    private SystemAdminAuthResponse BuildResponse(SystemAdminRecord admin, string refreshToken)
    {
        return new SystemAdminAuthResponse
        {
            AccessToken = _tokenService.GenerateAccessToken(admin.Id, admin.Username, "system_admin", Guid.Parse(HashRefreshToken(refreshToken)[..32])),
            AdminId = admin.Id,
            Username = admin.Username,
            Email = admin.Email,
            DisplayName = admin.DisplayName,
            Role = "system_admin",
            RefreshToken = refreshToken
        };
    }

    private bool IsMfaRequired(SystemAdminRecord admin)
        => admin.MfaEnabled || _configuration.GetValue("AdminAuth:RequireMfa", false);

    private static OperationResult<SystemAdminAuthResponse> InvalidCredentials()
        => OperationResult<SystemAdminAuthResponse>.Unauthorized("Invalid admin credentials.");

    private static string HashRefreshToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string HashRateLimitValue(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes((value ?? string.Empty).Trim().ToLowerInvariant()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
