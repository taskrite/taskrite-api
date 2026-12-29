using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Samples today's burndown point of every active sprint.</summary>
public sealed class SprintAnalyticsWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<SprintAnalyticsWorker> logger, WorkerReadinessRegistry readiness, IWorkerLeadership? leadership = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("SprintAnalytics:Enabled", false))
            return;
        var intervalMinutes = Math.Clamp(configuration.GetValue("SprintAnalytics:IntervalMinutes", 5), 1, 60);
        using var cycle = readiness.Start(nameof(SprintAnalyticsWorker), TimeSpan.FromMinutes(intervalMinutes + 2));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(intervalMinutes));
        do
        {
            try
            {
                cycle.Begin();
                if (await leadership.IsLeaderOrSoleAsync(nameof(SprintAnalyticsWorker), stoppingToken))
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<TaskSprintAnalyticsService>().CaptureActiveAsync(stoppingToken);
                }
                cycle.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                cycle.Failed();
                logger.LogError("FailureType={FailureType} Sprint analytics sampling failed", FailureCode.Of(ex));
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
