using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Common.Observability;

internal sealed class AdminErrorEventStore
{
    private readonly TaskRiteDatabase _database;
    private readonly ILogger _logger;

    public AdminErrorEventStore(IConfiguration configuration, ILogger logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task TryWriteAsync(AdminErrorEventRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO dbo.System_Admin_ErrorEvents
                    (Area, Endpoint, Method, StatusCode, Message, TraceId, CreatedAtUtc)
                VALUES
                    (@Area, @Endpoint, @Method, @StatusCode, @Message, @TraceId, SYSUTCDATETIME())",
                new
                {
                    Area = Truncate(record.Area, 120),
                    Endpoint = Truncate(record.Endpoint, 256),
                    Method = Truncate(record.Method, 16),
                    record.StatusCode,
                    Message = Truncate(record.Message, 1024),
                    TraceId = Truncate(record.TraceId, 128)
                },
                cancellationToken: cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("System admin error event write failed. FailureType={FailureType} TraceId={TraceId}", FailureCode.Of(ex), record.TraceId);
        }
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}

internal sealed record AdminErrorEventRecord(
    string Area,
    string Endpoint,
    string Method,
    int? StatusCode,
    string Message,
    string TraceId);
