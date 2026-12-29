using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Calls;

// Polling and enforcement run independently: a slow Analytics HTTP call cannot extend stale access.
public sealed class CallQuotaWorker(CallQuotaPolicy policy, ICloudflareUsageClient client,
    CallRegistry calls, TimeProvider clock, ILogger<CallQuotaWorker> logger, WorkerReadinessRegistry? readiness = null) : BackgroundService
{
    /// <summary>Names under which the two loops report their progress to the readiness check.</summary>
    public const string SyncProgress = "CallQuotaSync";
    public const string EnforceProgress = "CallQuotaEnforce";

    public override async Task StopAsync(CancellationToken ct)
    {
        policy.SetManualDisabled(true);
        try
        {
            await calls.EnforceAvailabilityAsync();
            await calls.SweepAsync(ct);
        }
        catch
        {
            logger.LogWarning("Call shutdown cleanup incomplete; credential TTL remains the fallback.");
        }
        await base.StopAsync(ct);
    }

    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(SyncUsageAsync(ct), EnforceAvailabilityAsync(ct));

    private async Task SyncUsageAsync(CancellationToken ct)
    {
        using var progress = readiness?.Start(SyncProgress, TimeSpan.FromSeconds(policy.PollSeconds * 2 + 30));
        DateTimeOffset? lastAttempt = null;
        CallUsagePeriod? attemptedPeriod = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        try
        {
            do
            {
                var period = policy.CurrentPeriod;
                if (!policy.CanQuery || period is null)
                    continue;
                // Failed attempts obey the polling interval; do not flood Cloudflare on errors.
                if (lastAttempt is not null && attemptedPeriod == period && clock.GetUtcNow() - lastAttempt < TimeSpan.FromSeconds(policy.PollSeconds))
                    continue;
                lastAttempt = clock.GetUtcNow();
                attemptedPeriod = period;
                progress?.Begin();
                try
                {
                    policy.Apply(await client.ReadAsync(period, ct));
                    progress?.Succeeded();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    progress?.Failed();
                    policy.Failure();
                    logger.LogWarning("Call analytics sync unavailable; quota policy remains fail-closed after cache expiry.");
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task EnforceAvailabilityAsync(CancellationToken ct)
    {
        using var progress = readiness?.Start(EnforceProgress, TimeSpan.FromSeconds(10));
        string? lastWarning = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        try
        {
            do
            {
                progress?.Begin();
                try
                {
                    var status = policy.Status();
                    if (lastWarning != status.WarningLevel)
                    {
                        lastWarning = status.WarningLevel;
                        if (lastWarning != "None")
                            logger.LogWarning("Call quota warning level changed to {Level}.", lastWarning);
                    }
                    await calls.EnforceAvailabilityAsync();
                    progress?.Succeeded();
                }
                catch
                {
                    progress?.Failed();
                    logger.LogWarning("Call availability notification failed; server admission policy remains enforced.");
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
