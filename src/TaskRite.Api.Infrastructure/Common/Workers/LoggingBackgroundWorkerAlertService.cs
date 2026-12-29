using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Observability;

namespace TaskRite.Api.Infrastructure.Common.Workers;

public sealed class LoggingBackgroundWorkerAlertService : IBackgroundWorkerAlertService
{
    private readonly ILogger<LoggingBackgroundWorkerAlertService> _logger;
    private readonly AdminErrorEventStore _store;

    public LoggingBackgroundWorkerAlertService(
        IConfiguration configuration,
        ILogger<LoggingBackgroundWorkerAlertService> logger)
    {
        _logger = logger;
        _store = new AdminErrorEventStore(configuration, logger);
    }

    public async Task ReportFailureAsync(BackgroundWorkerFailureAlert alert, CancellationToken cancellationToken = default)
    {
        var context = alert.Context is { Count: > 0 }
            ? string.Join(", ", alert.Context.Select(item => $"{item.Key}={item.Value}"))
            : "none";

        _logger.LogError(
            "Background worker alert. Worker={WorkerName}, Severity={Severity}, ConsecutiveFailures={ConsecutiveFailureCount}, ExceptionType={ExceptionType}, ExceptionMessage={ExceptionMessage}, OccurredAtUtc={OccurredAtUtc:o}, Context={Context}, Message={Message}",
            alert.WorkerName,
            alert.Severity,
            alert.ConsecutiveFailureCount,
            alert.ExceptionType,
            alert.ExceptionMessage,
            alert.OccurredAtUtc,
            context,
            alert.Message);

        var metadata = alert.Context is { Count: > 0 }
            ? $" Context={JsonSerializer.Serialize(alert.Context)}"
            : string.Empty;

        await _store.TryWriteAsync(new AdminErrorEventRecord(
            "BackgroundWorker",
            alert.WorkerName,
            alert.Severity,
            null,
            $"{alert.Message} Exception={alert.ExceptionType}: {alert.ExceptionMessage}. ConsecutiveFailures={alert.ConsecutiveFailureCount}.{metadata}",
            alert.WorkerName), cancellationToken);
    }
}
