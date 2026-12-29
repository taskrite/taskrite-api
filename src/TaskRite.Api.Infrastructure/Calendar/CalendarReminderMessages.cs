using System.Globalization;
using System.Net;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Calendar;

/// <summary>What the recipient of a due reminder, or of an "event started" notice, gets to read.</summary>
internal static class CalendarReminderMessages
{
    private const string DateFormat = "yyyy-MM-dd";
    private const string DateTimeFormat = "yyyy-MM-dd HH:mm";

    internal static CreateNotificationMessage Notification(CalendarReminderDeliveryDto delivery, InstallationTimeZone timeZone)
    {
        var isStarted = IsStartedNotice(delivery);
        return new CreateNotificationMessage
        {
            CalendarReminderDeliveryId = delivery.Id,
            MessageId = delivery.NotificationMessageId,
            UserIds = new[] { delivery.UserId },
            ProductId = 0,
            Title = isStarted ? "Event started" : "Event reminder",
            Content = isStarted
                ? $"{delivery.Title} has started."
                : $"{delivery.Title} starts on {StartText(delivery, timeZone)}.",
            Category = isStarted ? "calendar-started" : "calendar-reminder",
            Icon = "meeting",
            ActionUrl = EventPath(delivery)
        };
    }

    internal static SendEmailMessage Email(CalendarReminderDeliveryDto delivery, IConfiguration configuration, InstallationTimeZone timeZone) => new()
    {
        CalendarReminderDeliveryId = delivery.Id,
        MessageId = delivery.EmailMessageId,
        To = delivery.RecipientEmail,
        Subject = IsStartedNotice(delivery)
            ? $"TaskRite | {delivery.Title} has started"
            : $"TaskRite | Event reminder: {delivery.Title}",
        Body = EmailBody(delivery, configuration, timeZone),
        IsHtml = true
    };

    /// <summary>Names the time zone, because the server does not know the reader's own.</summary>
    private static string StartText(CalendarReminderDeliveryDto delivery, InstallationTimeZone timeZone) => delivery.AllDay
        ? delivery.StartDateTime.ToString(DateFormat, CultureInfo.InvariantCulture)
        : $"{timeZone.FromStored(delivery.StartDateTime).ToString(DateTimeFormat, CultureInfo.InvariantCulture)} ({timeZone.Id})";

    private static bool IsStartedNotice(CalendarReminderDeliveryDto delivery)
        => string.Equals(delivery.DeliveryType, "Started", StringComparison.OrdinalIgnoreCase);

    private static string EventPath(CalendarReminderDeliveryDto delivery)
        => $"/crm/calendar?eventId={delivery.CalendarEventId}&productId={delivery.ProductId}";

    private static string EncodeOr(string? value, string fallback) => WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(value) ? fallback : value);

    private static string EmailBody(CalendarReminderDeliveryDto delivery, IConfiguration configuration, InstallationTimeZone timeZone)
    {
        var isStarted = IsStartedNotice(delivery);
        var encodedName = EncodeOr(delivery.RecipientName, "TaskRite user");
        var encodedTitle = WebUtility.HtmlEncode(delivery.Title);
        var encodedStart = WebUtility.HtmlEncode(StartText(delivery, timeZone));
        var encodedLocation = EncodeOr(delivery.Location, "Not specified");
        var encodedMeetingUrl = EncodeOr(delivery.MeetingUrl, "Not specified");
        var encodedStatus = WebUtility.HtmlEncode(isStarted ? "Event started" : $"In {delivery.ReminderMinutes} min");
        var encodedActionUrl = WebUtility.HtmlEncode(FrontendAddress.BaseUrl(configuration) + EventPath(delivery));
        var preHeader = isStarted ? "Calendar event started" : "Calendar event reminder";
        var intro = isStarted
            ? "An event in your calendar is starting now. See the details below."
            : "This is the reminder for an event in your calendar. See the details below.";
        var footer = isStarted
            ? "This event start email was sent automatically by TaskRite Calendar."
            : "This reminder email was sent automatically by TaskRite Calendar.";

        return EmailLayout.Wrap("TaskRite Calendar", FrontendAddress.LogoUrl(configuration), $@"                                        <p style='margin:0 0 12px; font-size:14px; line-height:22px; color:#6b7280;'>{preHeader}</p>
                                        <h1 style='margin:0 0 20px; font-size:24px; line-height:32px; font-weight:700; color:#111827;'>{encodedTitle}</h1>
                                        <p style='margin:0 0 16px; font-size:15px; line-height:24px; color:#374151;'>Hello <strong style='color:#111827;'>{encodedName}</strong>,</p>
                                        <p style='margin:0 0 24px; font-size:15px; line-height:24px; color:#374151;'>{intro}</p>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px; background-color:#f9fafb; border:1px solid #d1d5db; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:18px 20px; border-bottom:1px solid #e5e7eb;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>Start</p>
                                                    <p style='margin:0; font-size:16px; line-height:24px; font-weight:700; color:#111827;'>{encodedStart}</p>
                                                </td>
                                            </tr>
                                            <tr>
                                                <td style='padding:18px 20px; border-bottom:1px solid #e5e7eb;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>Status</p>
                                                    <p style='margin:0; font-size:15px; line-height:23px; color:#111827;'>{encodedStatus}</p>
                                                </td>
                                            </tr>
                                            <tr>
                                                <td style='padding:18px 20px; border-bottom:1px solid #e5e7eb;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>Location</p>
                                                    <p style='margin:0; font-size:15px; line-height:23px; color:#111827;'>{encodedLocation}</p>
                                                </td>
                                            </tr>
                                            <tr>
                                                <td style='padding:18px 20px;'>
                                                    <p style='margin:0 0 6px; font-size:12px; line-height:18px; color:#6b7280;'>Meeting link</p>
                                                    <p style='margin:0; font-size:15px; line-height:23px; color:#111827;'>{encodedMeetingUrl}</p>
                                                </td>
                                            </tr>
                                        </table>

                                        <table role='presentation' cellspacing='0' cellpadding='0' border='0' style='margin:0 0 24px;'>
                                            <tr>
                                                <td style='border-radius:8px; background-color:#111827;'>
                                                    <a href='{encodedActionUrl}' target='_blank' style='display:inline-block; padding:12px 18px; font-size:14px; line-height:20px; color:#ffffff; text-decoration:none; font-weight:700;'>Open the event in TaskRite</a>
                                                </td>
                                            </tr>
                                        </table>

                                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#eff6ff; border:1px solid #bfdbfe; border-radius:10px;'>
                                            <tr>
                                                <td style='padding:16px 18px;'>
                                                    <p style='margin:0; font-size:13px; line-height:21px; color:#1e3a8a;'>You received this email because you own this event or take part in it.</p>
                                                </td>
                                            </tr>
                                        </table>
", footer, width: 640);
    }
}
