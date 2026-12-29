using TaskRite.Api.Application.ForgotPassword.Models;

namespace TaskRite.Api.Application.ForgotPassword;

public interface IForgotPasswordRepository
{
    Task<ForgotPasswordUser?> GetUserByEmailAsync(string email, CancellationToken cancellationToken = default);
    Task CreateCodeAsync(int userId, string email, string code, DateTime expiresAt, CancellationToken cancellationToken = default);
    Task<ForgotPasswordSmtpSettings?> GetActiveSmtpSettingsAsync(CancellationToken cancellationToken = default);
    Task<int?> VerifyCodeAsync(string email, string code, string resetToken, DateTime resetExpiry, CancellationToken cancellationToken = default);
    Task<string?> CompletePasswordResetAsync(string email, string resetToken, string passwordHash, CancellationToken cancellationToken = default);
}
