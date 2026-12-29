namespace TaskRite.Api.Application.Common.Interfaces;

public interface IBackgroundWorkerAlertService
{
    Task ReportFailureAsync(BackgroundWorkerFailureAlert alert, CancellationToken cancellationToken = default);
}

public sealed record BackgroundWorkerFailureAlert
{
    public required string WorkerName { get; init; }
    public required string Message { get; init; }
    public string Severity { get; init; } = "error";
    public string? ExceptionType { get; init; }
    public string? ExceptionMessage { get; init; }
    public int ConsecutiveFailureCount { get; init; }
    public DateTime OccurredAtUtc { get; init; } = DateTime.UtcNow;
    public IReadOnlyDictionary<string, string>? Context { get; init; }
}
