using TaskRite.Api.Infrastructure.Common.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Infrastructure.Common.Workers;

public sealed class SqlConnectionWarmupService : BackgroundService
{
    private static readonly TimeSpan WarmupInterval = TimeSpan.FromSeconds(60);

    private readonly IConfiguration _configuration;
    private readonly WorkerReadinessRegistry? _readiness;
    private WorkerReadinessRegistry.Cycle? _progress;
    private readonly ILogger<SqlConnectionWarmupService> _logger;

    public SqlConnectionWarmupService(
        IConfiguration configuration,
        ILogger<SqlConnectionWarmupService> logger, WorkerReadinessRegistry? readiness = null)
    {
        _configuration = configuration;
        _readiness = readiness;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var progress = _readiness?.Start(nameof(SqlConnectionWarmupService), WarmupInterval * 2 + TimeSpan.FromSeconds(30));
        _progress = progress;
        await WarmupAsync(stoppingToken);

        using var timer = new PeriodicTimer(WarmupInterval, _readiness?.Clock ?? TimeProvider.System);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await WarmupAsync(stoppingToken);
        }
    }

    private async Task WarmupAsync(CancellationToken cancellationToken)
    {
        _progress?.Begin();
        var databases = new[] { "Default", "Dashboard" }
            .Select(name => TaskRiteDatabase.Find(_configuration, name))
            .OfType<TaskRiteDatabase>()
            .DistinctBy(database => database.ConnectionString, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (databases.Length == 0)
            _progress?.Failed();

        foreach (var database in databases)
        {
            try
            {
                await using var connection = database.CreateConnection();
                await connection.OpenAsync(cancellationToken);

                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT 1";
                command.CommandTimeout = 5;
                await command.ExecuteScalarAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _progress?.Failed();
                _logger.LogWarning("FailureType={FailureType} SQL connection warmup failed.", FailureCode.Of(ex));
            }
        }
        _progress?.Succeeded();
    }
}
