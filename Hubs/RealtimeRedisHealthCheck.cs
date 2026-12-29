using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TaskRite.Api.Hubs;

// Degraded, not unhealthy: without Redis an instance still serves its own connections safely.
public sealed class RealtimeRedisHealthCheck(RealtimeRedisConnection redis) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var connection = await redis.GetAsync().WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
            await connection.GetDatabase().PingAsync().WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Realtime Redis unavailable.");
        }
    }
}
