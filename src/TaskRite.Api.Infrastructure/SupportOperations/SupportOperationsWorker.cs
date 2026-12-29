using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.SupportOperations;

/// <summary>Runs one SLA escalation cycle every 15 seconds while support operations are enabled and licensed.</summary>
public sealed class SupportOperationsWorker(
    IServiceScopeFactory scopes,
    IConfiguration config,
    ILogger<SupportOperationsWorker> logger,
    WorkerReadinessRegistry? readiness = null) : BackgroundService
{
    private static readonly TimeSpan CycleInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromSeconds(90);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!SupportOperationsSettings.IsEnabled(config))
            return;

        using var progress = (readiness ?? new WorkerReadinessRegistry()).Start(nameof(SupportOperationsWorker), ReadinessTimeout);
        while (!ct.IsCancellationRequested)
        {
            progress.Begin();
            try
            {
                using var scope = scopes.CreateScope();
                if (scope.ServiceProvider.GetRequiredService<IEntitlementService>().IsEntitlementAvailable)
                {
                    await scope.ServiceProvider.GetRequiredService<SupportEscalations>().Cycle(ct);
                    progress.Succeeded();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                progress.Failed();
                logger.LogWarning("Support operations cycle unavailable; FailureType={FailureType}", FailureCode.Of(ex));
            }

            try
            {
                await Task.Delay(CycleInterval, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
