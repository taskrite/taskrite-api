using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

/// <summary>Walks through the open follow-ups, one batch a minute, and cancels those whose people lost access.</summary>
public sealed class DeliveryFollowupReconciler(IServiceScopeFactory scopes, IConfiguration config, ILogger<DeliveryFollowupReconciler> logger,
    WorkerReadinessRegistry readiness, IWorkerLeadership? leadership = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!DeliveryFollowupService.Configured(config))
            return;
        using var cycle = readiness.Start(nameof(DeliveryFollowupReconciler), TimeSpan.FromMinutes(3));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var lastCheckedId = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                cycle.Begin();
                lastCheckedId = await ReconcileNextBatchAsync(lastCheckedId, stoppingToken);
                cycle.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                cycle.Failed();
                logger.LogWarning("Delivery follow-up reconciliation failed: {FailureType}", FailureCode.Of(ex));
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    /// <summary>Returns the last checked id; 0 starts again from the beginning, also after losing the leadership.</summary>
    private async Task<int> ReconcileNextBatchAsync(int afterId, CancellationToken ct)
    {
        if (!await WorkerLeadershipExtensions.IsLeaderOrSoleAsync(leadership, nameof(DeliveryFollowupReconciler), ct))
            return 0;
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DeliveryFollowupService>().ReconcileAsync(afterId, ct);
    }
}
