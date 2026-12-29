using System.Net;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Products;

public sealed class ProductNotificationService : IProductNotificationService
{
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly string _logoUrl;
    private readonly string _productsUrl;

    public ProductNotificationService(INotificationDispatcher notificationDispatcher, IEmailDispatcher emailDispatcher, IConfiguration configuration)
    {
        _notificationDispatcher = notificationDispatcher;
        _emailDispatcher = emailDispatcher;
        _logoUrl = FrontendAddress.LogoUrl(configuration);
        _productsUrl = $"{FrontendAddress.BaseUrl(configuration)}/crm/products";
    }

    public async Task SendInvitationNotificationAsync(int invitedUserId, string productName, string roleName, CancellationToken cancellationToken = default)
    {
        try
        {
            await _notificationDispatcher.DispatchAsync(new CreateNotificationMessage
            {
                UserIds = new[] { invitedUserId },
                Title = "New product invitation",
                Content = $"You were invited to {productName} as {roleName}.",
                Category = "team",
                Icon = "users",
                ActionUrl = "/crm/products"
            }, cancellationToken);
        }
        catch
        {
            // Notification delivery must not block invitation creation.
        }
    }

    public async Task SendInvitationEmailAsync(string invitedEmail, string invitedDisplayName, string productName, string roleName, string invitedByDisplayName, string invitationUrl, CancellationToken cancellationToken = default, Guid? deliveryAttemptId = null, int? deliveryEntityId = null)
    {
        if (string.IsNullOrWhiteSpace(invitedEmail))
        {
            return;
        }

        await _emailDispatcher.DispatchAsync(new SendEmailMessage
        {
            To = invitedEmail,
            Subject = $"TaskRite | You were invited to {productName}",
            Body = BuildInvitationBody(invitedDisplayName, productName, roleName, invitedByDisplayName, invitationUrl),
            IsHtml = true,
            DeliveryKind = "invitation",
            DeliveryEntityId = deliveryEntityId,
            DeliveryAttemptId = deliveryAttemptId
        }, cancellationToken);
    }

    public async Task SendMemberAddedEmailAsync(string memberEmail, string memberDisplayName, string productName, string roleName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(memberEmail))
        {
            return;
        }

        try
        {
            await _emailDispatcher.DispatchAsync(new SendEmailMessage
            {
                To = memberEmail,
                Subject = $"TaskRite | Your {productName} membership is active",
                Body = BuildMemberAddedBody(memberDisplayName, productName, roleName),
                IsHtml = true
            }, cancellationToken);
        }
        catch
        {
            // Email delivery must not block membership processing.
        }
    }

    private string BuildInvitationBody(string displayName, string productName, string roleName, string invitedByDisplayName, string invitationUrl)
    {
        var encodedName = EncodeOrDefault(displayName, "User");
        var encodedProduct = EncodeOrDefault(productName, "TaskRite product");
        var encodedRole = EncodeOrDefault(roleName, "member");
        var encodedInviter = EncodeOrDefault(invitedByDisplayName, "TaskRite administrator");
        var encodedInvitationUrl = WebUtility.HtmlEncode(invitationUrl);

        return BuildShell(
            title: "New product invitation",
            preHeader: "TaskRite product access",
            greetingName: encodedName,
            introHtml: $"<strong style='color:#111827;'>{encodedInviter}</strong> invited you to <strong style='color:#111827;'>{encodedProduct}</strong> with the <strong style='color:#111827;'>{encodedRole}</strong> role.",
            highlightLabel: "Product",
            highlightValue: encodedProduct,
            secondaryLabel: "Role",
            secondaryValue: encodedRole,
            actionUrl: encodedInvitationUrl,
            actionLabel: "Open the invitation",
            notice: $"To accept the invitation, and to create your account if you need one, <a href='{encodedInvitationUrl}' style='color:#2563eb;font-weight:700;'>open your invitation link</a>.",
            footer: "This invitation email was sent automatically by the TaskRite product management system.");
    }

    private string BuildMemberAddedBody(string displayName, string productName, string roleName)
    {
        var encodedName = EncodeOrDefault(displayName, "User");
        var encodedProduct = EncodeOrDefault(productName, "TaskRite product");
        var encodedRole = EncodeOrDefault(roleName, "member");

        return BuildShell(
            title: "Your product membership is active",
            preHeader: "TaskRite product membership",
            greetingName: encodedName,
            introHtml: $"Your membership of <strong style='color:#111827;'>{encodedProduct}</strong> is now active.",
            highlightLabel: "Product",
            highlightValue: encodedProduct,
            secondaryLabel: "Role",
            secondaryValue: encodedRole,
            actionUrl: _productsUrl,
            actionLabel: "Open Product Management",
            notice: "You can now use the tasks, the calendar and the other areas of the product that your permissions allow.",
            footer: "This membership email was sent automatically by the TaskRite product management system.");
    }

    private string BuildShell(string title, string preHeader, string greetingName, string introHtml, string highlightLabel, string highlightValue, string secondaryLabel, string secondaryValue, string actionUrl, string actionLabel, string notice, string footer)
    {
        return EmailLayout.Wrap(title, _logoUrl, $@"                                        <p style='margin:0 0 12px; font-size:14px; line-height:22px; color:#6b7280;'>{preHeader}</p>
                                        <h1 style='margin:0 0 20px; font-size:24px; line-height:32px; font-weight:700; color:#111827;'>{title}</h1>
                                        <p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{greetingName}</strong>,</p>
                                        <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>{introHtml}</p>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px; background-color:#f9fafb; border:1px solid #d1d5db; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:20px 22px; border-bottom:1px solid #e5e7eb;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>{highlightLabel}</p>
                                                    <p style='margin:0; font-size:16px; line-height:24px; font-weight:700; color:#111827;'>{highlightValue}</p>
                                                </td>
                                            </tr>
                                            <tr>
                                                <td style='padding:20px 22px;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>{secondaryLabel}</p>
                                                    <p style='margin:0; font-size:16px; line-height:24px; font-weight:700; color:#111827;'>{secondaryValue}</p>
                                                </td>
                                            </tr>
                                        </table>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px;'>
                                            <tr>
                                                <td align='left'>
                                                    <a href='{actionUrl}' style='display:inline-block; padding:12px 18px; background-color:#2563eb; color:#ffffff; border-radius:8px; font-size:14px; line-height:20px; font-weight:700; text-decoration:none;'>{actionLabel}</a>
                                                </td>
                                            </tr>
                                        </table>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#eff6ff; border:1px solid #bfdbfe; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:16px 18px;'>
                                                    <p style='margin:0; font-size:13px; line-height:21px; color:#1e3a8a;'>{notice}</p>
                                                </td>
                                            </tr>
                                        </table>
", footer);
    }

    private static string EncodeOrDefault(string? value, string fallback)
    {
        return WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(value) ? fallback : value.Trim());
    }
}

