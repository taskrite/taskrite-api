using TaskRite.Api.Application.ForgotPassword.Models;

namespace TaskRite.Api.Application.ForgotPassword;

public interface IForgotPasswordEmailSender
{
    Task SendResetCodeAsync(ForgotPasswordSmtpSettings? settings, string toEmail, string displayName, string code, DateTime expiresAtUtc, CancellationToken cancellationToken = default);
}

