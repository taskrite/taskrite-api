using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Cdn;

public sealed class CdnObjectDeletionWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<CdnObjectDeletionWorker> logger, WorkerReadinessRegistry? readiness = null) : BackgroundService
{
    /// <summary>Jobs handled in one pass before the worker reports progress again.</summary>
    private const int MaxJobsPerPass = 25;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!DeploymentSettings.IsSaaS(configuration) && !string.Equals(configuration["Storage:Provider"], "R2", StringComparison.OrdinalIgnoreCase))
            return;
        using var progress = readiness?.Start(nameof(CdnObjectDeletionWorker), TimeSpan.FromMinutes(2));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), readiness?.Clock ?? TimeProvider.System);
        do
        {
            progress?.Begin();
            try
            {
                var handled = 0;
                while (handled < MaxJobsPerPass && await ProcessOneAsync(stoppingToken))
                    handled++;
                progress?.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                progress?.Failed();
                logger.LogError("CDN object deletion worker pass failed. FailureType={FailureType}", FailureCode.Of(error));
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<bool> ProcessOneAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<ICdnObjectDeletionQueue>();
        var storage = scope.ServiceProvider.GetRequiredService<IPrivateObjectStorage>();
        var processor = new CdnObjectDeletionProcessor(queue, storage, configuration,
            scope.ServiceProvider.GetRequiredService<ILogger<CdnObjectDeletionProcessor>>());
        return await processor.ProcessOneAsync(cancellationToken);
    }
}
