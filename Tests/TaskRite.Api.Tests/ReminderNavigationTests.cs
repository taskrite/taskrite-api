using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Calendar;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ReminderNavigationTests
{
    [Fact]
    public async Task Reminder_link_carries_product_scope_without_broadcasting_to_other_product_members()
    {
        var repository = new Repo();
        var capture = new Capture();
        using var provider = new ServiceCollection()
            .AddSingleton<ICalendarReminderRepository>(repository)
            .AddSingleton<INotificationDispatcher>(capture)
            .AddSingleton<IEmailDispatcher>(capture)
            .BuildServiceProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CalendarReminders:SendEmail"] = "false" }).Build();
        var worker = new CalendarReminderBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            config,
            NullLogger<CalendarReminderBackgroundService>.Instance,
            null!);
        await (Task)typeof(CalendarReminderBackgroundService).GetMethod(
            "ProcessDueRemindersAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, [CancellationToken.None])!;
        Assert.NotNull(capture.Message);
        Assert.Equal("/crm/calendar?eventId=41&productId=202", capture.Message.ActionUrl);
        Assert.Equal(0, capture.Message.ProductId);
        Assert.Equal([7], capture.Message.UserIds);
        Assert.True(repository.Sent);
        Assert.False(repository.Failed);
    }

    sealed class Capture : INotificationDispatcher, IEmailDispatcher
    {
        public CreateNotificationMessage? Message;

        public Task DispatchAsync(CreateNotificationMessage message, CancellationToken ct = default)
        {
            Message = message;
            return Task.CompletedTask;
        }

        public Task DispatchAsync(SendEmailMessage message, CancellationToken ct = default) => throw new InvalidOperationException("Email must not be sent");
    }

    sealed class Repo : ICalendarReminderRepository
    {
        public bool Sent, Failed;
        public Task<CalendarReminderDeliveryDto?> GetAuthorizedRecipientAsync(long id, CancellationToken ct = default) => Task.FromResult<CalendarReminderDeliveryDto?>(null);
        public Task<bool> RenewAndAuthorizeAsync(long id, Guid claimId, CancellationToken ct = default) => Task.FromResult(true);
        public Task MarkEmailStartedAsync(long id, Guid claimId, CancellationToken ct = default) => throw new InvalidOperationException();

        public Task<IReadOnlyCollection<CalendarReminderDeliveryDto>> ClaimDueDeliveriesAsync(DateTime now, int size, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyCollection<CalendarReminderDeliveryDto>>([new()
            {
                Id = 1, CalendarEventId = 41, ProductId = 202, UserId = 7, Title = "Review", StartDateTime = DateTime.UtcNow.AddMinutes(10)
            }]);

        public Task MarkSentAsync(long id, Guid claimId, CancellationToken ct = default)
        {
            Sent = true;
            return Task.CompletedTask;
        }

        public Task MarkNotificationSentAsync(long id, Guid claimId, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkEmailSentAsync(long id, Guid claimId, CancellationToken ct = default) => throw new InvalidOperationException();

        public Task MarkFailedAsync(long id, Guid claimId, string error, int max, CancellationToken ct = default)
        {
            Failed = true;
            return Task.CompletedTask;
        }
    }
}
