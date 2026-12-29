using System.Data.Common;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Hubs;

namespace TaskRite.Api.HealthChecks;

/// <summary>Reports an instance that cannot deliver realtime events, and lets it take a lost lease again.</summary>
public sealed class RealtimeTopologyHealthCheck(IRealtimeTopologyGuard topology, ILogger<RealtimeTopologyHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await topology.EnsureAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (InvalidOperationException error)
        {
            return Unavailable(error);
        }
        catch (DbException error)
        {
            return Unavailable(error);
        }
    }

    private HealthCheckResult Unavailable(Exception error)
    {
        logger.LogError("Realtime instance lease unavailable. FailureType={FailureType}", FailureCode.Of(error));
        return HealthCheckResult.Unhealthy("Realtime instance lease unavailable.");
    }
}
