using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Sends sprint events that the request that caused them could not deliver.</summary>
public sealed class SprintEventOutboxWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<SprintEventOutboxWorker> logger, WorkerReadinessRegistry readiness) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("SprintAnalytics:OutboxEnabled", false))
            return;
        using var cycle = readiness.Start(nameof(SprintEventOutboxWorker), TimeSpan.FromMinutes(2));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                cycle.Begin();
                using var scope = scopes.CreateScope();
                await SprintEventOutbox.DrainAsync(
                    TaskRiteDatabase.From(configuration),
                    scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>(),
                    stoppingToken);
                cycle.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                cycle.Failed();
                logger.LogError("FailureType={FailureType} Sprint event dispatch failed", FailureCode.Of(ex));
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
