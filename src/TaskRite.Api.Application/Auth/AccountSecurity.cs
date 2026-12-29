using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;

namespace TaskRite.Api.Application.Auth;

/// <summary>One signed-in browser or app of the current user (a refresh-token family).</summary>
public sealed class AccountSessionDto
{
    public Guid Id { get; set; }
    public DateTime SignedInAt { get; set; }
    public DateTime LastActiveAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string? IpAddress { get; set; }
    public bool IsCurrent { get; set; }
}

public sealed class ChangePasswordRequest
{
    public string? CurrentPassword { get; set; }
    public string? NewPassword { get; set; }
    public string? ConfirmPassword { get; set; }
}

public sealed class AccountSecurityMessageDto
{
    public string Message { get; set; } = string.Empty;
    public int RevokedSessions { get; set; }
}

public interface IAccountSecurityRepository
{
    /// <summary>Active sessions: not revoked, not expired, issued for the user's current security version.</summary>
    Task<IReadOnlyList<AccountSessionDto>> ListActiveSessionsAsync(int userId, CancellationToken cancellationToken = default);
}

public interface IAccountSecurityService
{
    Task<OperationResult<AccountSecurityMessageDto>> ChangePasswordAsync(int userId, ChangePasswordRequest request, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyList<AccountSessionDto>>> ListSessionsAsync(int userId, Guid? currentSession, CancellationToken cancellationToken = default);
    Task<OperationResult<AccountSecurityMessageDto>> RevokeSessionAsync(int userId, Guid sessionId, Guid? currentSession, CancellationToken cancellationToken = default);
    Task<OperationResult<AccountSecurityMessageDto>> RevokeOtherSessionsAsync(int userId, Guid? currentSession, CancellationToken cancellationToken = default);
}

/// <summary>
/// Self-service account security: change the own password and see / end the own signed-in sessions.
/// A password change goes through the Users critical-change trigger, which revokes every session (including
/// this one) and invalidates pending login codes, so the person signs in again with the new password.
/// </summary>
public sealed class AccountSecurityService : IAccountSecurityService
{
    public const int MinimumPasswordLength = 8;
    public const int MaximumPasswordLength = 128;

    private readonly IAuthRepository _auth;
    private readonly IAccountSecurityRepository _repository;
    private readonly IAuthSessionValidator _sessions;
    private readonly IDistributedRateLimiter _rateLimiter;

    public AccountSecurityService(IAuthRepository auth, IAccountSecurityRepository repository, IAuthSessionValidator sessions, IDistributedRateLimiter rateLimiter)
    {
        _auth = auth;
        _repository = repository;
        _sessions = sessions;
        _rateLimiter = rateLimiter;
    }

    public async Task<OperationResult<AccountSecurityMessageDto>> ChangePasswordAsync(int userId, ChangePasswordRequest request, string clientIp, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return OperationResult<AccountSecurityMessageDto>.Unauthorized("Invalid session.");
        var rateLimit = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AccountChangePassword,
            AuthAttemptBudget.Dimensions(userId.ToString(), clientIp),
            5, TimeSpan.FromMinutes(15), cancellationToken);
        if (!rateLimit.IsAllowed)
            return OperationResult<AccountSecurityMessageDto>.TooManyRequests($"Too many attempts. Retry in {rateLimit.RetryAfterSeconds} seconds.");

        if (request == null || string.IsNullOrEmpty(request.CurrentPassword) || string.IsNullOrEmpty(request.NewPassword))
            return OperationResult<AccountSecurityMessageDto>.Validation("Current and new passwords are required.");
        if (request.NewPassword != request.ConfirmPassword)
            return OperationResult<AccountSecurityMessageDto>.Validation("New passwords do not match.");
        if (request.NewPassword.Length < MinimumPasswordLength)
            return OperationResult<AccountSecurityMessageDto>.Validation($"New password must be at least {MinimumPasswordLength} characters.");
        if (request.NewPassword.Length > MaximumPasswordLength)
            return OperationResult<AccountSecurityMessageDto>.Validation($"New password can be at most {MaximumPasswordLength} characters.");
        if (request.NewPassword == request.CurrentPassword)
            return OperationResult<AccountSecurityMessageDto>.Validation("New password must be different from the current password.");

        var user = await _auth.GetPasswordVerificationUserAsync(userId, cancellationToken);
        if (user == null || !user.Value.IsActive)
            return OperationResult<AccountSecurityMessageDto>.Unauthorized("Invalid session.");
        if (!PasswordHasher.VerifyPassword(request.CurrentPassword, user.Value.PasswordHash, out _))
            return OperationResult<AccountSecurityMessageDto>.Validation("Current password is incorrect.");

        // Compare-and-swap on the stored hash: a concurrent change (or reset) wins and this one is rejected.
        if (!await _auth.UpdatePasswordHashAsync(userId, user.Value.PasswordHash, PasswordHasher.HashPassword(request.NewPassword), cancellationToken))
            return OperationResult<AccountSecurityMessageDto>.Conflict("The password was changed in the meantime. Reload the page and try again.");

        return OperationResult<AccountSecurityMessageDto>.Success(new AccountSecurityMessageDto
        {
            Message = "Your password was changed. For your security, all sessions were closed; sign in again with your new password.",
        });
    }

    public async Task<OperationResult<IReadOnlyList<AccountSessionDto>>> ListSessionsAsync(int userId, Guid? currentSession, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return OperationResult<IReadOnlyList<AccountSessionDto>>.Unauthorized("Invalid session.");
        var sessions = await _repository.ListActiveSessionsAsync(userId, cancellationToken);
        foreach (var session in sessions)
            session.IsCurrent = currentSession.HasValue && session.Id == currentSession.Value;
        IReadOnlyList<AccountSessionDto> ordered = sessions.OrderByDescending(session => session.IsCurrent).ThenByDescending(session => session.LastActiveAt).ToList();
        return OperationResult<IReadOnlyList<AccountSessionDto>>.Success(ordered);
    }

    public async Task<OperationResult<AccountSecurityMessageDto>> RevokeSessionAsync(int userId, Guid sessionId, Guid? currentSession, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return OperationResult<AccountSecurityMessageDto>.Unauthorized("Invalid session.");
        if (sessionId == Guid.Empty)
            return OperationResult<AccountSecurityMessageDto>.Validation("No session selected.");
        if (currentSession == sessionId)
            return OperationResult<AccountSecurityMessageDto>.Validation("Sign out to close the session on this device.");
        var revoked = await _sessions.RevokeUserSessionsAsync(userId, new[] { sessionId }, cancellationToken);
        if (revoked == 0)
            return OperationResult<AccountSecurityMessageDto>.NotFound("Session not found or already closed.");
        return OperationResult<AccountSecurityMessageDto>.Success(new AccountSecurityMessageDto { Message = "Session closed.", RevokedSessions = revoked });
    }

    public async Task<OperationResult<AccountSecurityMessageDto>> RevokeOtherSessionsAsync(int userId, Guid? currentSession, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return OperationResult<AccountSecurityMessageDto>.Unauthorized("Invalid session.");
        var others = (await _repository.ListActiveSessionsAsync(userId, cancellationToken))
            .Select(session => session.Id)
            .Where(id => id != currentSession)
            .ToList();
        var revoked = others.Count == 0 ? 0 : await _sessions.RevokeUserSessionsAsync(userId, others, cancellationToken);
        return OperationResult<AccountSecurityMessageDto>.Success(new AccountSecurityMessageDto
        {
            Message = revoked == 0 ? "There are no other sessions to close." : "Other sessions were closed.",
            RevokedSessions = revoked,
        });
    }
}
