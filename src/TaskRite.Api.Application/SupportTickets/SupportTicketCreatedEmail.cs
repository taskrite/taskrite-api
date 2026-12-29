using System.Net;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

/// <summary>The mail that tells a department about a new ticket. User-supplied text is HTML-encoded.</summary>
public sealed record SupportTicketCreatedEmail(string Subject, string Body)
{
    public static SupportTicketCreatedEmail Compose(
        int ticketId,
        CreateSupportTicketRequest request,
        string? fromDepartmentName,
        string toDepartmentName,
        string? creatorName)
    {
        var ticketCode = $"SUP-{ticketId}";
        var subject = $"TaskRite | New support ticket {ticketCode}";
        var title = WebUtility.HtmlEncode(request.Title ?? "Support ticket");
        var description = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(request.Description) ? "No description was entered." : request.Description);
        var priority = WebUtility.HtmlEncode(request.Priority ?? "medium");
        var fromDepartment = WebUtility.HtmlEncode(fromDepartmentName ?? "Unknown department");
        var toDepartment = WebUtility.HtmlEncode(toDepartmentName);
        var actorName = WebUtility.HtmlEncode(creatorName ?? "Unknown user");

        var body = $@"
                <div style=""font-family:Arial,sans-serif;color:#0f172a;line-height:1.5"">
                    <h2 style=""margin:0 0 12px"">New support ticket created</h2>
                    <p style=""margin:0 0 16px"">A new support ticket was assigned to your department.</p>
                    <table style=""border-collapse:collapse;width:100%;max-width:640px"">
                        <tr><td style=""padding:6px 0;font-weight:600"">Ticket</td><td style=""padding:6px 0"">{ticketCode}</td></tr>
                        <tr><td style=""padding:6px 0;font-weight:600"">Title</td><td style=""padding:6px 0"">{title}</td></tr>
                        <tr><td style=""padding:6px 0;font-weight:600"">Priority</td><td style=""padding:6px 0"">{priority}</td></tr>
                        <tr><td style=""padding:6px 0;font-weight:600"">From department</td><td style=""padding:6px 0"">{fromDepartment}</td></tr>
                        <tr><td style=""padding:6px 0;font-weight:600"">Responsible department</td><td style=""padding:6px 0"">{toDepartment}</td></tr>
                        <tr><td style=""padding:6px 0;font-weight:600"">Created by</td><td style=""padding:6px 0"">{actorName}</td></tr>
                    </table>
                    <p style=""margin:16px 0 4px;font-weight:600"">Description</p>
                    <p style=""margin:0;white-space:pre-line"">{description}</p>
                </div>";

        return new SupportTicketCreatedEmail(subject, body);
    }
}
