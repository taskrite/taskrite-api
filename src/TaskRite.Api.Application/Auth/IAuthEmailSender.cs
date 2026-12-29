using TaskRite.Api.Application.Auth.Models;

namespace TaskRite.Api.Application.Auth;

public interface IAuthEmailSender
{
    Task SendLoginOtpAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string code, CancellationToken cancellationToken = default);
    Task SendLoginOtpAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string code, DateTime expiresAtUtc, CancellationToken cancellationToken = default)
        => SendLoginOtpAsync(settings, toEmail, displayName, code, cancellationToken);
    Task SendEmailVerificationAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string verificationUrl, CancellationToken cancellationToken = default);
    Task SendEmailVerificationAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string verificationUrl, CancellationToken cancellationToken, Guid? deliveryAttemptId, int? deliveryEntityId)
        => SendEmailVerificationAsync(settings, toEmail, displayName, verificationUrl, cancellationToken);
    Task SendWelcomeAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string accountName, string workspaceName, bool hasWorkspace, CancellationToken cancellationToken = default);
}

