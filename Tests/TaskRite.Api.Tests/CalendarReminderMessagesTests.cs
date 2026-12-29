using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Calendar;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CalendarReminderMessagesTests
{
    private static readonly IConfiguration Configuration = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["App:FrontendBaseUrl"] = "https://app.example.test/" })
        .Build();

    // The event starts at 09:30 on the clock of the database, UTC+03:00.
    private static readonly InstallationTimeZone NewYork = InstallationTimeZone.Find("America/New_York")!;

    private static CalendarReminderDeliveryDto Delivery(string type) => new()
    {
        Id = 11,
        CalendarEventId = 5,
        ProductId = 3,
        UserId = 8,
        DeliveryType = type,
        ReminderMinutes = 15,
        Title = "<b>Plan</b>",
        RecipientEmail = "person@example.test",
        StartDateTime = new DateTime(2026, 3, 4, 9, 30, 0)
    };

    [Theory]
    [InlineData("Reminder", "Event reminder", "calendar-reminder", "starts on 2026-03-04 01:30 (America/New_York).")]
    [InlineData("started", "Event started", "calendar-started", "has started.")]
    public void Notification_describes_the_kind_of_delivery(string type, string title, string category, string contentEnd)
    {
        var message = CalendarReminderMessages.Notification(Delivery(type), NewYork);

        Assert.Equal(title, message.Title);
        Assert.Equal(category, message.Category);
        Assert.EndsWith(contentEnd, message.Content);
        Assert.Equal("/crm/calendar?eventId=5&productId=3", message.ActionUrl);
        Assert.Equal(11, message.CalendarReminderDeliveryId);
        Assert.Equal(8, Assert.Single(message.UserIds));
    }

    [Fact]
    public void An_all_day_event_is_announced_with_its_date_only()
    {
        var delivery = Delivery("Reminder");
        (delivery.StartDateTime, delivery.AllDay) = (new DateTime(2026, 3, 4), true);

        Assert.EndsWith("starts on 2026-03-04.", CalendarReminderMessages.Notification(delivery, NewYork).Content);
    }

    [Fact]
    public void Email_encodes_event_text_and_links_to_the_event()
    {
        var message = CalendarReminderMessages.Email(Delivery("Reminder"), Configuration, NewYork);

        Assert.Equal("person@example.test", message.To);
        Assert.True(message.IsHtml);
        Assert.Contains("&lt;b&gt;Plan&lt;/b&gt;", message.Body);
        Assert.DoesNotContain("<b>Plan</b>", message.Body);
        Assert.Contains("In 15 min", message.Body);
        Assert.Contains("https://app.example.test/crm/calendar?eventId=5&amp;productId=3", message.Body);
    }
}
