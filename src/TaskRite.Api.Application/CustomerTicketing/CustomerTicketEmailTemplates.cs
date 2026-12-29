using System.Net;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>HTML bodies of the e-mails sent to external customers. Every inserted value is HTML encoded.</summary>
public static class CustomerTicketEmailTemplates
{
    private const int MessagePreviewLength = 480;
    private const string AutomaticMailFooter =
        "This email was sent automatically by the TaskRite customer support system. Please do not reply to it; send your replies through the support portal.";

    public static string PortalLink(CustomerTicketCustomerDto customer, string portalUrl)
    {
        var companyName = WebUtility.HtmlEncode(customer.CompanyName);
        var contactName = WebUtility.HtmlEncode(customer.ContactName);
        var encodedUrl = WebUtility.HtmlEncode(portalUrl);

        return WrapInLayout(
            eyebrow: "TaskRite Support Portal",
            title: "Your support portal access is ready",
            $"""
            <p style="margin:0 0 16px;font-size:15px;line-height:1.7;color:#334155;">Hello {contactName},</p>
            <p style="margin:0 0 18px;font-size:15px;line-height:1.7;color:#334155;">Here is your secure support portal link for {companyName}. Use it to follow your tickets, open new ones and talk to our operations team in one conversation.</p>
            <p style="margin:26px 0;">
              <a href="{encodedUrl}" style="display:inline-block;background:#0f172a;color:#ffffff;text-decoration:none;border-radius:10px;padding:12px 18px;font-size:14px;font-weight:700;">Open the support portal</a>
            </p>
            <p style="margin:0 0 10px;font-size:13px;line-height:1.6;color:#64748b;">If the button does not work, copy this link into your browser:</p>
            <p style="margin:0;padding:12px 14px;background:#f8fafc;border:1px solid #e2e8f0;border-radius:8px;word-break:break-all;font-size:13px;line-height:1.6;color:#334155;">{encodedUrl}</p>
            """,
            footer: "This email was sent by the TaskRite customer support system.");
    }

    public static string OperationsReply(CustomerTicketCustomerDto customer, CustomerTicketDetailDto ticket, string responderName, string messageBody)
    {
        var contactName = WebUtility.HtmlEncode(customer.ContactName);
        var companyName = WebUtility.HtmlEncode(customer.CompanyName);
        var ticketSubject = WebUtility.HtmlEncode(CustomerTicketReference.WithSubject(ticket.Reference, ticket.Subject));
        var responder = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(responderName) ? "Operations team" : responderName.Trim());
        var messagePreview = WebUtility.HtmlEncode(CreateMessagePreview(messageBody));
        var statusLabel = WebUtility.HtmlEncode(FormatTicketStatus(ticket.Status));

        return WrapInLayout(
            eyebrow: "TaskRite Customer Support",
            title: "New reply to your support ticket",
            $"""
            <p style="margin:0 0 16px;font-size:15px;line-height:1.7;color:#334155;">Hello {contactName},</p>
            <p style="margin:0 0 18px;font-size:15px;line-height:1.7;color:#334155;">Our operations team replied to the support ticket <strong>{ticketSubject}</strong> you opened for {companyName}.</p>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="margin:20px 0;border:1px solid #e2e8f0;border-radius:10px;overflow:hidden;">
              <tr>
                <td style="padding:14px 16px;background:#f8fafc;border-bottom:1px solid #e2e8f0;font-size:12px;font-weight:700;letter-spacing:.12em;text-transform:uppercase;color:#64748b;">New reply</td>
              </tr>
              <tr>
                <td style="padding:16px;">
                  <p style="margin:0 0 8px;font-size:13px;color:#64748b;">{responder} replied</p>
                  <p style="margin:0;font-size:15px;line-height:1.7;color:#0f172a;">{messagePreview}</p>
                </td>
              </tr>
            </table>
            <p style="margin:0;font-size:13px;line-height:1.7;color:#64748b;">Current status: <strong style="color:#334155;">{statusLabel}</strong>. Use the support portal link you received to see the details and earlier messages, and to reply to this ticket.</p>
            """);
    }

    public static string StatusChanged(CustomerTicketCustomerDto customer, CustomerTicketDetailDto ticket, string? oldStatus, string? newStatus)
    {
        var contactName = WebUtility.HtmlEncode(customer.ContactName);
        var companyName = WebUtility.HtmlEncode(customer.CompanyName);
        var ticketSubject = WebUtility.HtmlEncode(CustomerTicketReference.WithSubject(ticket.Reference, ticket.Subject));
        var oldStatusLabel = WebUtility.HtmlEncode(FormatTicketStatus(oldStatus));
        var newStatusLabel = WebUtility.HtmlEncode(FormatTicketStatus(newStatus));

        return WrapInLayout(
            eyebrow: "TaskRite Customer Support",
            title: "The status of your support ticket changed",
            $"""
            <p style="margin:0 0 16px;font-size:15px;line-height:1.7;color:#334155;">Hello {contactName},</p>
            <p style="margin:0 0 18px;font-size:15px;line-height:1.7;color:#334155;">The status of the support ticket <strong>{ticketSubject}</strong> you opened for {companyName} changed.</p>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="margin:20px 0;border:1px solid #e2e8f0;border-radius:10px;overflow:hidden;">
              <tr>
                <td style="padding:16px;background:#f8fafc;width:50%;border-right:1px solid #e2e8f0;">
                  <div style="font-size:11px;font-weight:700;letter-spacing:.12em;text-transform:uppercase;color:#94a3b8;">Previous status</div>
                  <div style="margin-top:8px;font-size:15px;font-weight:700;color:#475569;">{oldStatusLabel}</div>
                </td>
                <td style="padding:16px;background:#ffffff;width:50%;">
                  <div style="font-size:11px;font-weight:700;letter-spacing:.12em;text-transform:uppercase;color:#2563eb;">New status</div>
                  <div style="margin-top:8px;font-size:15px;font-weight:700;color:#0f172a;">{newStatusLabel}</div>
                </td>
              </tr>
            </table>
            <p style="margin:0;font-size:13px;line-height:1.7;color:#64748b;">Use the support portal link you received to follow your ticket.</p>
            """);
    }

    private static string WrapInLayout(string eyebrow, string title, string bodyContent, string footer = AutomaticMailFooter)
    {
        var encodedEyebrow = WebUtility.HtmlEncode(eyebrow);
        var encodedTitle = WebUtility.HtmlEncode(title);

        return $"""
        <!doctype html>
        <html>
        <body style="margin:0;background:#f3f5f9;font-family:Arial,Helvetica,sans-serif;color:#0f172a;">
          <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f3f5f9;padding:32px 16px;">
            <tr>
              <td align="center">
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:640px;background:#ffffff;border:1px solid #e2e8f0;border-radius:12px;overflow:hidden;">
                  <tr>
                    <td style="padding:24px 28px;border-bottom:1px solid #e2e8f0;">
                      <div style="font-size:12px;font-weight:700;letter-spacing:.14em;text-transform:uppercase;color:#2563eb;">{encodedEyebrow}</div>
                      <h1 style="margin:12px 0 0;font-size:24px;line-height:1.25;color:#0f172a;">{encodedTitle}</h1>
                    </td>
                  </tr>
                  <tr>
                    <td style="padding:28px;">
                      {bodyContent}
                    </td>
                  </tr>
                  <tr>
                    <td style="padding:18px 28px;background:#f8fafc;border-top:1px solid #e2e8f0;font-size:12px;line-height:1.6;color:#64748b;">
                      {footer}
                    </td>
                  </tr>
                </table>
              </td>
            </tr>
          </table>
        </body>
        </html>
        """;
    }

    private static string CreateMessagePreview(string messageBody)
    {
        var normalized = (messageBody ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        return normalized.Length <= MessagePreviewLength ? normalized : normalized[..MessagePreviewLength] + "...";
    }

    private static string FormatTicketStatus(string? status)
    {
        return (status ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "open" => "Open",
            "waiting-on-operations" => "Waiting for our team",
            "waiting-on-customer" => "Waiting for your reply",
            "resolved" => "Resolved",
            "closed" => "Closed",
            "" => "-",
            var value => value
        };
    }
}
