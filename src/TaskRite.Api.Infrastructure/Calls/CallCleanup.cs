using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Calls;

public sealed class CallCleanup(CallRegistry calls, ILogger<CallCleanup> logger, WorkerReadinessRegistry? readiness = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var progress = readiness?.Start(nameof(CallCleanup), TimeSpan.FromSeconds(30));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), readiness?.Clock ?? TimeProvider.System);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                progress?.Begin();
                try
                {
                    await calls.SweepAsync(stoppingToken);
                    progress?.Succeeded();
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    progress?.Failed();
                    logger.LogWarning("Call cleanup could not complete; retrying on next tick.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
