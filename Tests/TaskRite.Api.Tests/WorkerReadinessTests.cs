using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Calendar;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class WorkerReadinessTests
{
    [Fact]
    public void CycleFailureCannotBeOverwrittenByOuterSuccessAndRestartHasNewGeneration()
    {
        var clock = new VoiceCallTests.Clock();
        var registry = new WorkerReadinessRegistry(clock);
        Assert.Equal("unobserved", registry.Status("worker"));
        using var first = registry.Start("worker", TimeSpan.FromMinutes(1));
        Assert.Equal("starting", registry.Status("worker"));
        first.Begin();
        first.Failed();
        first.Succeeded();
        Assert.Equal("failed", registry.Status("worker"));
        first.Begin();
        first.Succeeded();
        Assert.Equal("succeeded", registry.Status("worker"));
        first.Begin(); // A routine running cycle does not flap a recent healthy observation.
        Assert.Equal("succeeded", registry.Status("worker"));
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.Equal("stale", registry.Status("worker"));
        using var restarted = registry.Start("worker", TimeSpan.FromMinutes(1));
        Assert.Equal("starting", registry.Status("worker"));
        first.Succeeded();
        first.Dispose();
        Assert.Equal("starting", registry.Status("worker"));
        restarted.Begin();
        restarted.Succeeded();
        Assert.Equal("succeeded", registry.Status("worker"));
        restarted.Dispose();
        Assert.Equal("stopped", registry.Status("worker"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CalendarActualLoopObservesSuccessClaimFailureAndPerDeliveryFailure(bool failClaim, bool failDelivery)
    {
        var repository = new ReminderRepository { FailClaim = failClaim, ReturnDelivery = failDelivery };
        var dispatcher = new Dispatcher { Fail = failDelivery };
        using var provider = new ServiceCollection().AddSingleton<ICalendarReminderRepository>(repository)
            .AddSingleton<INotificationDispatcher>(dispatcher).AddSingleton<IEmailDispatcher>(dispatcher).BuildServiceProvider();
        var registry = new WorkerReadinessRegistry();
        var config = Config(new() { ["CalendarReminders:Enabled"] = "true" });
        using var worker = new CalendarReminderBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(), config,
            NullLogger<CalendarReminderBackgroundService>.Instance, new Alerts(), registry);
        await worker.StartAsync(default);
        var expected = failClaim || failDelivery ? "failed" : "succeeded";
        await Until(() => registry.Status(nameof(CalendarReminderBackgroundService)) == expected && repository.FailedDeliveries == (failDelivery ? 1 : 0));
        Assert.Equal(failDelivery ? 1 : 0, repository.FailedDeliveries);
        await worker.StopAsync(default);
        Assert.Equal("stopped", registry.Status(nameof(CalendarReminderBackgroundService)));
        // New instance starts from unobserved work, not the previous instance's success.
        repository.FailClaim = false;
        repository.ReturnDelivery = false;
        dispatcher.Fail = false;
        using var restarted = new CalendarReminderBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(), config,
            NullLogger<CalendarReminderBackgroundService>.Instance, new Alerts(), registry);
        await restarted.StartAsync(default);
        await Until(() => registry.Status(nameof(CalendarReminderBackgroundService)) == "succeeded");
        await restarted.StopAsync(default);
    }

    [Fact]
    public async Task EnabledSprintPlaceholderDoesNotCertifyCompletionAndDisabledDoesNoWork()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        foreach (var enabled in new[] { false, true })
        {
            var registry = new WorkerReadinessRegistry();
            using var worker = new SprintCompletionBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(),
                Config(new() { ["SprintCompletion:Enabled"] = enabled.ToString() }), NullLogger<SprintCompletionBackgroundService>.Instance, registry);
            await worker.StartAsync(default);
            if (enabled)
                await Until(() => registry.Status(nameof(SprintCompletionBackgroundService)) == "failed");
            else
                Assert.Equal("unobserved", registry.Status(nameof(SprintCompletionBackgroundService)));
            await worker.StopAsync(default);
        }
    }

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private sealed class Alerts : IBackgroundWorkerAlertService
    {
        public Task ReportFailureAsync(BackgroundWorkerFailureAlert alert, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Dispatcher : INotificationDispatcher, IEmailDispatcher
    {
        public bool Fail;

        public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
            => Fail ? Task.FromException(new IOException("Synthetic delivery failure")) : Task.CompletedTask;

        public Task DispatchAsync(SendEmailMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ReminderRepository : ICalendarReminderRepository
    {
        public bool FailClaim, ReturnDelivery;
        public int FailedDeliveries;

        public Task<IReadOnlyCollection<CalendarReminderDeliveryDto>> ClaimDueDeliveriesAsync(DateTime nowUtc, int batchSize, CancellationToken cancellationToken = default)
            => FailClaim ? Task.FromException<IReadOnlyCollection<CalendarReminderDeliveryDto>>(new IOException("Synthetic claim failure"))
                : Task.FromResult<IReadOnlyCollection<CalendarReminderDeliveryDto>>(
                    ReturnDelivery
                        ? new[]
                        {
                            new CalendarReminderDeliveryDto
                            {
                                Id = 1,
                                Title = "Synthetic",
                                ClaimId = Guid.NewGuid(),
                                NotificationMessageId = Guid.NewGuid(),
                                EmailMessageId = Guid.NewGuid()
                            }
                        }
                        : Array.Empty<CalendarReminderDeliveryDto>());

        public Task<CalendarReminderDeliveryDto?> GetAuthorizedRecipientAsync(long deliveryId, CancellationToken cancellationToken = default)
            => Task.FromResult<CalendarReminderDeliveryDto?>(null);

        public Task<bool> RenewAndAuthorizeAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task MarkEmailStartedAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task MarkFailedAsync(long deliveryId, Guid claimId, string error, int maxRetryCount, CancellationToken cancellationToken = default)
        {
            FailedDeliveries++;
            return Task.CompletedTask;
        }

        public Task MarkSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkNotificationSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkEmailSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
