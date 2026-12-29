using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class NotificationOutboxWorker(
    IConfiguration config,
    IServiceScopeFactory scopes,
    WorkerReadinessRegistry registry,
    ILogger<NotificationOutboxWorker> log) : BackgroundService
{
    public const string Name = "NotificationOutboxV1";
    private static readonly Meter Meter = new("TaskRite.NotificationOutboxV1");
    private static readonly Counter<long> Claimed = Meter.CreateCounter<long>("outbox.claimed");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>("outbox.cycle_failures");
    private static readonly TimeSpan CycleInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(90);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Disabled is not healthy/observed and never opens SQL. Runtime enabling requires restart.
        if (!NotificationOutboxStore.DispatcherEnabled(config))
            return;
        using var cycle = registry.Start(Name, StaleAfter);
        while (!stoppingToken.IsCancellationRequested)
        {
            cycle.Begin();
            try
            {
                Claimed.Add(await RunCycleAsync(stoppingToken));
                cycle.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                cycle.Failed();
                Failures.Add(1);
                log.LogWarning("OutboxCycleFailed FailureType={FailureType}; payload and connection omitted.", FailureCode.Of(ex));
            }

            try
            {
                await Task.Delay(CycleInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task<int> RunCycleAsync(CancellationToken stoppingToken)
    {
        if (!NotificationOutboxStore.Enabled(config) || !NotificationOutboxStore.DispatcherEnabled(config))
            throw new NotificationOutboxUnavailableException();

        using var scope = scopes.CreateScope();
        var cycle = new NotificationOutboxCycle(
            scope.ServiceProvider.GetRequiredService<INotificationOutboxQueue>(),
            scope.ServiceProvider.GetRequiredService<INotificationDispatcher>());
        return await cycle.RunAsync(stoppingToken);
    }
}
