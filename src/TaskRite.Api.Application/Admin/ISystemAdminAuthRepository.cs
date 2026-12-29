using TaskRite.Api.Application.Admin.Models;

namespace TaskRite.Api.Application.Admin;

public interface ISystemAdminAuthRepository
{
    Task<SystemAdminRecord?> GetByUsernameOrEmailAsync(string usernameOrEmail, CancellationToken cancellationToken = default);
    Task CreateRefreshTokenAsync(int adminId, string tokenHash, DateTime expiresAtUtc, string ip, CancellationToken cancellationToken = default);
    Task<SystemAdminRecord?> RotateRefreshTokenAsync(string oldTokenHash, string newTokenHash, DateTime expiresAtUtc, string ip, CancellationToken cancellationToken = default);
    Task RevokeRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken = default);
    Task RevokeAllRefreshTokensAsync(int adminId, CancellationToken cancellationToken = default);
    Task UpdateLastLoginAsync(int adminId, string ip, CancellationToken cancellationToken = default);
}
