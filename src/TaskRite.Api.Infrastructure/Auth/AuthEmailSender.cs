using System.Net;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Auth;

public sealed class AuthEmailSender : IAuthEmailSender
{
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly string _frontendBaseUrl;
    private readonly string _logoUrl;

    public AuthEmailSender(IEmailDispatcher emailDispatcher, IConfiguration configuration)
    {
        _emailDispatcher = emailDispatcher;
        _frontendBaseUrl = FrontendAddress.BaseUrl(configuration);
        _logoUrl = FrontendAddress.LogoUrl(configuration);
    }

    public Task SendLoginOtpAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string code, CancellationToken cancellationToken = default)
        => SendLoginOtpAsync(settings, toEmail, displayName, code, DateTime.UtcNow.AddMinutes(5), cancellationToken);

    public async Task SendLoginOtpAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string code, DateTime expiresAtUtc, CancellationToken cancellationToken = default)
    {
        await _emailDispatcher.DispatchAsync(new SendEmailMessage
        {
            ExpiresAtUtc = expiresAtUtc,
            To = toEmail,
            Subject = "TaskRite | Sign-in Verification Code",
            Body = BuildBody(displayName, code, _logoUrl),
            IsHtml = true
        }, cancellationToken);
    }

    public Task SendEmailVerificationAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string verificationUrl, CancellationToken cancellationToken = default)
        => SendEmailVerificationAsync(settings, toEmail, displayName, verificationUrl, cancellationToken, null, null);

    public async Task SendEmailVerificationAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string verificationUrl, CancellationToken cancellationToken, Guid? deliveryAttemptId, int? deliveryEntityId)
    {
        await _emailDispatcher.DispatchAsync(new SendEmailMessage
        {
            To = toEmail,
            Subject = "TaskRite | Verify Your Account",
            DeliveryKind = "verification",
            DeliveryEntityId = deliveryEntityId,
            DeliveryAttemptId = deliveryAttemptId,
            Body = BuildVerificationBody(displayName, verificationUrl, _logoUrl),
            IsHtml = true
        }, cancellationToken);
    }

    public async Task SendWelcomeAsync(AuthSmtpSettings? settings, string toEmail, string displayName, string accountName, string workspaceName, bool hasWorkspace, CancellationToken cancellationToken = default)
    {
        await _emailDispatcher.DispatchAsync(new SendEmailMessage
        {
            To = toEmail,
            Subject = hasWorkspace ? "TaskRite | Your Workspace Is Ready" : "TaskRite | Welcome",
            Body = hasWorkspace
                ? BuildWorkspaceWelcomeBody(displayName, accountName, workspaceName, _logoUrl, _frontendBaseUrl)
                : BuildUserWelcomeBody(displayName, _logoUrl, _frontendBaseUrl),
            IsHtml = true
        }, cancellationToken);
    }

    private static string BuildBody(string name, string code, string logoUrl)
    {
        var encodedName = WebUtility.HtmlEncode(name);
        var encodedCode = WebUtility.HtmlEncode(code);

        return EmailLayout.Wrap("TaskRite Sign-in Verification Code", logoUrl, $@"                                        <p style='margin:0 0 12px; font-size:14px; line-height:22px; color:#6b7280;'>Secure sign-in verification</p>
                                        <h1 style='margin:0 0 20px; font-size:24px; line-height:32px; font-weight:700; color:#111827;'>Complete your sign-in</h1>
                                        <p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{encodedName}</strong>,</p>
                                        <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>Use the one-time verification code below to sign in to your TaskRite account securely.</p>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px;'>
                                            <tr>
                                                <td align='center' style='background-color:#f9fafb; border:1px solid #d1d5db; border-radius:10px; padding:22px 16px;'>
                                                    <span style='display:inline-block; font-size:34px; line-height:42px; font-weight:700; letter-spacing:8px; color:#111827; font-family:Arial, Helvetica, sans-serif;'>{encodedCode}</span>
                                                </td>
                                            </tr>
                                        </table>

                                        <p style='margin:0 0 24px; font-size:14px; line-height:22px; color:#4b5563;'>This code is valid for <strong style='color:#111827;'>5 minutes</strong>. For your security, do not share it with anyone, including the TaskRite team.</p>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#fef2f2; border:1px solid #fecaca; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:16px 18px;'>
                                                    <p style='margin:0; font-size:13px; line-height:21px; color:#7f1d1d;'>If you did not start this sign-in, please change your password and check the recent activity on your account.</p>
                                                </td>
                                            </tr>
                                        </table>
", "This email was sent automatically by the TaskRite security verification system.");
    }

    private static string BuildVerificationBody(string name, string verificationUrl, string logoUrl)
    {
        var encodedName = WebUtility.HtmlEncode(name);
        var encodedUrl = WebUtility.HtmlEncode(verificationUrl);

        return EmailLayout.Wrap("TaskRite Account Verification", logoUrl, $@"                                        <p style='margin:0 0 12px; font-size:14px; line-height:22px; color:#6b7280;'>Account verification</p>
                                        <h1 style='margin:0 0 20px; font-size:24px; line-height:32px; font-weight:700; color:#111827;'>Verify your TaskRite account</h1>
                                        <p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{encodedName}</strong>,</p>
                                        <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>Click the button below to verify your email address and keep using your account.</p>

                                        <table role='presentation' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px;'>
                                            <tr>
                                                <td bgcolor='#2563eb' style='border-radius:10px;'>
                                                    <a href='{encodedUrl}' target='_blank' rel='noopener noreferrer' style='display:inline-block; padding:14px 22px; font-size:15px; line-height:20px; color:#ffffff; text-decoration:none; font-weight:700; border-radius:10px;'>Verify My Account</a>
                                                </td>
                                            </tr>
                                        </table>

                                        <p style='margin:0 0 16px; font-size:14px; line-height:22px; color:#4b5563;'>This link is valid for <strong style='color:#111827;'>48 hours</strong>.</p>
                                        <p style='margin:0; font-size:12px; line-height:18px; color:#6b7280; word-break:break-all;'>If the button does not work, paste this address into your browser:<br />{encodedUrl}</p>
", "This email was sent automatically by the TaskRite account verification system.");
    }

    private static string BuildWorkspaceWelcomeBody(string name, string accountName, string workspaceName, string logoUrl, string appUrl)
    {
        var encodedName = WebUtility.HtmlEncode(name);
        var encodedAccountName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(accountName) ? "your company" : accountName);
        var encodedWorkspaceName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(workspaceName) ? "workspace" : workspaceName);

        return BuildWelcomeShell(
            "Workspace ready",
            $"TaskRite is ready for {encodedAccountName}",
            $@"<p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{encodedName}</strong>,</p>
               <p style='margin:0 0 18px; font-size:15px; line-height:24px; color:#374151;'>The <strong style='color:#111827;'>{encodedWorkspaceName}</strong> workspace of the <strong style='color:#111827;'>{encodedAccountName}</strong> account is verified.</p>
               <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>Invite your team and start managing tasks, sprints, support and operations in one place.</p>",
            "Go to Workspace",
            "Your workspace is now active. You can manage your plan and team from the profile menu.",
            logoUrl,
            appUrl
        );
    }

    private static string BuildUserWelcomeBody(string name, string logoUrl, string appUrl)
    {
        var encodedName = WebUtility.HtmlEncode(name);

        return BuildWelcomeShell(
            "Welcome",
            "Your TaskRite account is ready",
            $@"<p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{encodedName}</strong>,</p>
               <p style='margin:0 0 18px; font-size:15px; line-height:24px; color:#374151;'>Your email address is verified and your TaskRite account is ready to use.</p>
               <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>You can create your workspace later to manage tasks, the calendar, support and reports with your team in one place.</p>",
            "Go to TaskRite",
            "Your account is active even without a workspace. When you are ready, start one from product management.",
            logoUrl,
            appUrl
        );
    }

    private static string BuildWelcomeShell(string eyebrow, string title, string bodyHtml, string buttonText, string footerNote, string logoUrl, string appUrl)
    {
        return EmailLayout.Wrap("Welcome to TaskRite", logoUrl, $@"                                        <p style='margin:0 0 12px; font-size:14px; line-height:22px; color:#2563eb; font-weight:700;'>{eyebrow}</p>
                                        <h1 style='margin:0 0 20px; font-size:24px; line-height:32px; font-weight:700; color:#111827;'>{title}</h1>
                                        {bodyHtml}
                                        <table role='presentation' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px;'>
                                            <tr>
                                                <td bgcolor='#2563eb' style='border-radius:10px;'>
                                                    <a href='{appUrl}' target='_blank' rel='noopener noreferrer' style='display:inline-block; padding:14px 22px; font-size:15px; line-height:20px; color:#ffffff; text-decoration:none; font-weight:700; border-radius:10px;'>{buttonText}</a>
                                                </td>
                                            </tr>
                                        </table>
                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#eff6ff; border:1px solid #bfdbfe; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:16px 18px;'>
                                                    <p style='margin:0; font-size:13px; line-height:21px; color:#1e3a8a;'>{footerNote}</p>
                                                </td>
                                            </tr>
                                        </table>
", "This email was sent automatically by the TaskRite account system.");
    }
}

