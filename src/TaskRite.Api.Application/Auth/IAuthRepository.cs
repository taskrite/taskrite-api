using TaskRite.Api.Application.Auth.Models;

namespace TaskRite.Api.Application.Auth;

public interface IAuthRepository
{
    Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken = default);
    Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken = default);
    Task<RegisterResponse> RegisterSelfServeAccountAsync(
        RegisterRequest request,
        string passwordHash,
        string accountSlug,
        string emailVerificationToken,
        DateTime emailVerificationTokenExpiry,
        CancellationToken cancellationToken = default);
    Task<AuthUserRecord?> GetUserForLoginAsync(string username, CancellationToken cancellationToken = default);
    Task<AuthVerificationUserRecord?> GetUserForVerificationAsync(string username, CancellationToken cancellationToken = default);
    Task<string> EnsureEmailVerificationTokenAsync(int userId, string candidate, DateTime expiry, CancellationToken cancellationToken = default);
    Task<AuthVerificationUserRecord?> ClaimEmailVerificationTokenAsync(string token, CancellationToken cancellationToken = default);
    Task CreateLoginOtpAsync(int userId, string code, string tempToken, DateTime expiresAt, CancellationToken cancellationToken = default);
    Task<AuthSmtpSettings?> GetActiveSmtpSettingsAsync(CancellationToken cancellationToken = default);
    Task<int?> ClaimLoginOtpAsync(string tempToken, string code, CancellationToken cancellationToken = default);
    Task<AuthOtpUserRecord?> GetOtpUserAsync(int userId, CancellationToken cancellationToken = default);
    Task<Guid> CreateRefreshTokenAsync(int userId, string token, DateTime expiresAt, string ip, CancellationToken cancellationToken = default);
    Task<(AuthRefreshUserRecord? User, bool Revoked)> RotateRefreshTokenAsync(string oldToken, string newToken, DateTime expiresAt, string ip, CancellationToken cancellationToken = default);
    Task<bool> RevokeRefreshTokenAsync(string token, int userId, CancellationToken cancellationToken = default);
    Task<bool> RevokeRefreshTokenAsync(string token, CancellationToken cancellationToken = default);
    Task<(string PasswordHash, bool IsActive)?> GetPasswordVerificationUserAsync(int userId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Compare-and-set hash upgrade: writes <paramref name="passwordHash"/> only while the stored hash still equals
    /// <paramref name="expectedCurrentHash"/> (the one just verified). False means the credential changed concurrently
    /// (e.g. a password reset) and the caller must not continue the sign-in with the old password.
    /// </summary>
    Task<bool> UpdatePasswordHashAsync(int userId, string expectedCurrentHash, string passwordHash, CancellationToken cancellationToken = default);
}
