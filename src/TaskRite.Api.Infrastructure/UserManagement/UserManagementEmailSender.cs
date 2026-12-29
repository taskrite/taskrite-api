using System.Net;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.UserManagement;

public sealed class UserManagementEmailSender : IUserManagementEmailSender
{
    private readonly IEmailDispatcher _emailDispatcher;

    private readonly string _logoUrl;

    public UserManagementEmailSender(IEmailDispatcher emailDispatcher, IConfiguration configuration)
    {
        _emailDispatcher = emailDispatcher;
        _logoUrl = FrontendAddress.LogoUrl(configuration);
    }

    public async Task SendPasswordEmailAsync(UserPasswordEmailMessage message, CancellationToken cancellationToken = default)
    {
        await _emailDispatcher.DispatchAsync(new SendEmailMessage
        {
            To = message.Email,
            Subject = message.IsReset ? "TaskRite | Password Reset Details" : "TaskRite | Your User Account Was Created",
            Body = BuildBody(message),
            IsHtml = true
        }, cancellationToken);
    }

    private string BuildBody(UserPasswordEmailMessage message)
    {
        var encodedName = WebUtility.HtmlEncode(message.Name);
        var encodedUsername = WebUtility.HtmlEncode(message.Username);
        var encodedPassword = WebUtility.HtmlEncode(message.GeneratedPassword);

        var preHeader = message.IsReset ? "Password reset notice" : "New user account";
        var title = message.IsReset ? "Your password was reset" : "Your TaskRite account is ready";
        var intro = message.IsReset
            ? "A temporary password was created for your TaskRite account. You can sign in with the details below."
            : "Your TaskRite account was created. You can sign in with the details below.";
        var notice = message.IsReset
            ? "If you did not request this, please contact your administrator and check the security of your account."
            : "For your security, we recommend changing your password after your first sign-in.";
        var footer = message.IsReset
            ? "This password reset email was sent automatically by the TaskRite user management system."
            : "This account creation email was sent automatically by the TaskRite user management system.";

        return EmailLayout.Wrap(title, _logoUrl, $@"                                        <p style='margin:0 0 12px; font-size:14px; line-height:22px; color:#6b7280;'>{preHeader}</p>
                                        <h1 style='margin:0 0 20px; font-size:24px; line-height:32px; font-weight:700; color:#111827;'>{title}</h1>
                                        <p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{encodedName}</strong>,</p>
                                        <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>{intro}</p>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px; background-color:#f9fafb; border:1px solid #d1d5db; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:20px 22px; border-bottom:1px solid #e5e7eb;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>Username</p>
                                                    <p style='margin:0; font-size:16px; line-height:24px; font-weight:700; color:#111827;'>{encodedUsername}</p>
                                                </td>
                                            </tr>
                                            <tr>
                                                <td style='padding:20px 22px;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>Temporary password</p>
                                                    <p style='margin:0; font-size:20px; line-height:28px; font-weight:700; letter-spacing:2px; color:#111827;'>{encodedPassword}</p>
                                                </td>
                                            </tr>
                                        </table>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#eff6ff; border:1px solid #bfdbfe; border-radius:10px; margin:0 0 18px;'>
                                            <tr>
                                                <td style='padding:16px 18px;'>
                                                    <p style='margin:0; font-size:13px; line-height:21px; color:#1e3a8a;'>{notice}</p>
                                                </td>
                                            </tr>
                                        </table>

                                        <p style='margin:0; font-size:13px; line-height:21px; color:#6b7280;'>After signing in, you can change your password in your profile settings.</p>
", footer);
    }
}

