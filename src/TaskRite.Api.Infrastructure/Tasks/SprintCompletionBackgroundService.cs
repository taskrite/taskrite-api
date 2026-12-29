using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class SprintCompletionBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WorkerReadinessRegistry? _readiness;
    private readonly IConfiguration _configuration;
    private readonly ILogger<SprintCompletionBackgroundService> _logger;

    public SprintCompletionBackgroundService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<SprintCompletionBackgroundService> logger,
        WorkerReadinessRegistry? readiness = null)
    {
        _scopeFactory = scopeFactory;
        _readiness = readiness;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("SprintCompletion:Enabled", false))
        {
            _logger.LogInformation("Sprint completion worker is disabled.");
            return;
        }

        var intervalMinutes = Math.Max(5, _configuration.GetValue("SprintCompletion:PollingIntervalMinutes", 30));

        using var progress = _readiness?.Start(nameof(SprintCompletionBackgroundService), TimeSpan.FromMinutes(intervalMinutes) * 2 + TimeSpan.FromSeconds(30));
        while (!stoppingToken.IsCancellationRequested)
        {
            progress?.Begin();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                _logger.LogDebug("Sprint completion worker tick completed.");
                progress?.Failed(); // No sprint completion operation is implemented in this worker.
            }
            catch (Exception ex)
            {
                progress?.Failed();
                _logger.LogError("FailureType={FailureType} Sprint completion worker failed.", FailureCode.Of(ex));
            }

            await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), _readiness?.Clock ?? TimeProvider.System, stoppingToken);
        }
    }
}
