using System.Net;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.ForgotPassword.Models;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.ForgotPassword;

public sealed class ForgotPasswordEmailSender : IForgotPasswordEmailSender
{
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly string _logoUrl;

    public ForgotPasswordEmailSender(IEmailDispatcher emailDispatcher, IConfiguration configuration)
    {
        _emailDispatcher = emailDispatcher;
        _logoUrl = FrontendAddress.LogoUrl(configuration);
    }

    public async Task SendResetCodeAsync(ForgotPasswordSmtpSettings? settings, string toEmail, string displayName, string code, DateTime expiresAtUtc, CancellationToken cancellationToken = default)
    {
        await _emailDispatcher.DispatchAsync(new SendEmailMessage
        {
            ExpiresAtUtc = expiresAtUtc,
            To = toEmail,
            Subject = "TaskRite | Password Reset Code",
            Body = BuildBody(displayName, code, MinutesUntil(expiresAtUtc), _logoUrl),
            IsHtml = true
        }, cancellationToken);
    }

    // Rounded up: the moments between creating the code and writing the email must not cost a whole minute.
    private static int MinutesUntil(DateTime expiresAtUtc)
        => Math.Max(1, (int)Math.Ceiling((expiresAtUtc - DateTime.UtcNow).TotalMinutes));

    private static string BuildBody(string name, string code, int validMinutes, string logoUrl)
    {
        var encodedName = WebUtility.HtmlEncode(name);
        var encodedCode = WebUtility.HtmlEncode(code);

        return EmailLayout.Wrap("TaskRite Password Reset Code", logoUrl, $@"                                        <p style='margin:0 0 12px; font-size:14px; line-height:22px; color:#6b7280;'>Password reset verification</p>
                                        <h1 style='margin:0 0 20px; font-size:24px; line-height:32px; font-weight:700; color:#111827;'>Reset your password</h1>
                                        <p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{encodedName}</strong>,</p>
                                        <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>We received a request to reset the password of your TaskRite account. Use the one-time verification code below to continue.</p>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px;'>
                                            <tr>
                                                <td align='center' style='background-color:#f9fafb; border:1px solid #d1d5db; border-radius:10px; padding:22px 16px;'>
                                                    <span style='display:inline-block; font-size:34px; line-height:42px; font-weight:700; letter-spacing:8px; color:#111827; font-family:Arial, Helvetica, sans-serif;'>{encodedCode}</span>
                                                </td>
                                            </tr>
                                        </table>

                                        <p style='margin:0 0 24px; font-size:14px; line-height:22px; color:#4b5563;'>This code is valid for <strong style='color:#111827;'>{validMinutes} min</strong>. For your security, do not share it with anyone, including the TaskRite team.</p>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#fef2f2; border:1px solid #fecaca; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:16px 18px;'>
                                                    <p style='margin:0; font-size:13px; line-height:21px; color:#7f1d1d;'>If you did not request this password reset, ignore this code and check the recent activity on your account.</p>
                                                </td>
                                            </tr>
                                        </table>
", "This email was sent automatically by the TaskRite security verification system.");
    }
}

