using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Calendar;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CalendarReminderReliabilityTests
{
    [Fact]
    public void NonCalendarEnvelopeSerializationRetainsItsExistingShape()
    {
        Assert.DoesNotContain("CalendarReminderDeliveryId", JsonSerializer.Serialize(new SendEmailMessage()));
        Assert.DoesNotContain("CalendarReminderDeliveryId", JsonSerializer.Serialize(new CreateNotificationMessage()));
        Assert.Contains("CalendarReminderDeliveryId", JsonSerializer.Serialize(new SendEmailMessage { CalendarReminderDeliveryId = 1 }));
    }

    [Fact]
    public async Task AuthorizedDeliveryKeepsStableChannelIdentityAndCompletesBothChannels()
    {
        var repo = new Repository();
        var dispatch = new Dispatch();
        await Run(repo, dispatch);
        Assert.Single(dispatch.Notifications);
        Assert.Single(dispatch.Emails);
        Assert.Equal(repo.Delivery.NotificationMessageId, dispatch.Notifications[0].MessageId);
        Assert.Equal(repo.Delivery.EmailMessageId, dispatch.Emails[0].MessageId);
        Assert.Equal(repo.Delivery.Id, dispatch.Emails[0].CalendarReminderDeliveryId);
        Assert.True(repo.NotificationMarked);
        Assert.True(repo.EmailMarked);
        Assert.True(repo.Completed);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    public async Task AuthorizationLossAtEachSendBoundaryStopsFurtherDelivery(int deniedCheck, int expectedNotifications)
    {
        var repo = new Repository { DeniedCheck = deniedCheck };
        var dispatch = new Dispatch();
        await Run(repo, dispatch);
        Assert.Equal(expectedNotifications, dispatch.Notifications.Count);
        Assert.Empty(dispatch.Emails);
        Assert.False(repo.EmailStarted);
        Assert.False(repo.Completed);
    }

    [Fact]
    public async Task EmailFailurePreservesNotificationCheckpointAndRecordsFailureAfterDispatchStarted()
    {
        var repo = new Repository();
        var dispatch = new Dispatch { FailEmail = true };
        await Run(repo, dispatch);
        Assert.True(repo.NotificationMarked);
        Assert.True(repo.EmailStarted);
        Assert.False(repo.EmailMarked);
        Assert.False(repo.Completed);
        Assert.Equal(nameof(IOException), repo.Error);
    }

    [Fact]
    public async Task RecoveredNotificationCheckpointDoesNotDispatchItAgain()
    {
        var repo = new Repository();
        repo.Delivery.NotificationSentAtUtc = DateTime.UtcNow;
        var dispatch = new Dispatch();
        await Run(repo, dispatch);
        Assert.Empty(dispatch.Notifications);
        Assert.Single(dispatch.Emails);
        Assert.True(repo.Completed);
    }

    [Fact]
    public async Task LostClaimIsNotCompletedOrRetriedByOldWorker()
    {
        var repo = new Repository { LoseClaim = true };
        var dispatch = new Dispatch();
        await Run(repo, dispatch);
        Assert.Empty(dispatch.Notifications);
        Assert.Empty(dispatch.Emails);
        Assert.False(repo.Completed);
        Assert.Null(repo.Error);
    }

    [Fact]
    public async Task DispatchGuardsRecheckRecipientAndEmailAndLeaveNonCalendarMessagesUnchanged()
    {
        var repo = new Repository();
        var mail = new SendEmailMessage { CalendarReminderDeliveryId = 1, To = "user@fixture.invalid" };
        var notification = new CreateNotificationMessage { CalendarReminderDeliveryId = 1, UserIds = new[] { 7 }, ProductId = 0 };
        Assert.True(await CalendarReminderDispatchGuard.AllowedAsync(mail, repo, default));
        Assert.True(await CalendarReminderDispatchGuard.AllowedAsync(notification, repo, default));
        Assert.False(await CalendarReminderDispatchGuard.AllowedAsync(mail with { To = "other@fixture.invalid" }, repo, default));
        Assert.False(await CalendarReminderDispatchGuard.AllowedAsync(notification with { UserIds = new[] { 8 } }, repo, default));
        repo.Authorized = false;
        Assert.False(await CalendarReminderDispatchGuard.AllowedAsync(mail, repo, default));
        Assert.False(await CalendarReminderDispatchGuard.AllowedAsync(notification, repo, default));
        Assert.True(await CalendarReminderDispatchGuard.AllowedAsync(new SendEmailMessage(), null, default));
        Assert.True(await CalendarReminderDispatchGuard.AllowedAsync(new CreateNotificationMessage(), null, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CalendarReminderDispatchGuard.AllowedAsync(mail, null, default));
    }

    private static async Task Run(Repository repo, Dispatch dispatch)
    {
        using var services = new ServiceCollection().AddSingleton<ICalendarReminderRepository>(repo)
            .AddSingleton<INotificationDispatcher>(dispatch).AddSingleton<IEmailDispatcher>(dispatch).BuildServiceProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { { "CalendarReminders:Enabled", "true" } }).Build();
        using var worker = new CalendarReminderBackgroundService(services.GetRequiredService<IServiceScopeFactory>(), config,
            NullLogger<CalendarReminderBackgroundService>.Instance, new Alerts());
        await worker.StartAsync(default);
        await repo.Finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await worker.StopAsync(default);
    }

    private sealed class Repository : ICalendarReminderRepository
    {
        public readonly CalendarReminderDeliveryDto Delivery = new()
        {
            Id = 1,
            UserId = 7,
            ProductId = 3,
            Title = "Synthetic",
            StartDateTime = new(2026, 3, 4, 9, 30, 0),
            RecipientEmail = "user@fixture.invalid",
            ClaimId = Guid.NewGuid(),
            NotificationMessageId = Guid.NewGuid(),
            EmailMessageId = Guid.NewGuid()
        };

        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Authorized = true, NotificationMarked, EmailStarted, EmailMarked, Completed, LoseClaim;
        public int DeniedCheck;
        private int checks;
        public string? Error;

        public Task<IReadOnlyCollection<CalendarReminderDeliveryDto>> ClaimDueDeliveriesAsync(DateTime nowUtc, int batchSize, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<CalendarReminderDeliveryDto>>(new[] { Delivery });

        public Task<CalendarReminderDeliveryDto?> GetAuthorizedRecipientAsync(long id, CancellationToken cancellationToken = default)
            => Task.FromResult(Authorized ? Delivery : null);

        public Task<bool> RenewAndAuthorizeAsync(long id, Guid claim, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Delivery.ClaimId, claim);
            if (LoseClaim)
            {
                Finished.TrySetResult();
                throw new CalendarReminderClaimLostException();
            }
            var allowed = ++checks != DeniedCheck;
            if (!allowed)
                Finished.TrySetResult();
            return Task.FromResult(allowed);
        }

        public Task MarkNotificationSentAsync(long id, Guid claim, CancellationToken cancellationToken = default)
        {
            NotificationMarked = true;
            return Task.CompletedTask;
        }

        public Task MarkEmailStartedAsync(long id, Guid claim, CancellationToken cancellationToken = default)
        {
            EmailStarted = true;
            return Task.CompletedTask;
        }

        public Task MarkEmailSentAsync(long id, Guid claim, CancellationToken cancellationToken = default)
        {
            EmailMarked = true;
            return Task.CompletedTask;
        }

        public Task MarkSentAsync(long id, Guid claim, CancellationToken cancellationToken = default)
        {
            Completed = true;
            Finished.TrySetResult();
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(long id, Guid claim, string error, int maxRetryCount, CancellationToken cancellationToken = default)
        {
            Error = error;
            Finished.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class Dispatch : INotificationDispatcher, IEmailDispatcher
    {
        public readonly List<CreateNotificationMessage> Notifications = new();
        public readonly List<SendEmailMessage> Emails = new();
        public bool FailEmail;

        public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
        {
            Notifications.Add(message);
            return Task.CompletedTask;
        }

        public Task DispatchAsync(SendEmailMessage message, CancellationToken cancellationToken = default)
        {
            Emails.Add(message);
            return FailEmail ? Task.FromException(new IOException("synthetic")) : Task.CompletedTask;
        }
    }

    private sealed class Alerts : IBackgroundWorkerAlertService
    {
        public Task ReportFailureAsync(BackgroundWorkerFailureAlert alert, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
