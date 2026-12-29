using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Common.HealthChecks;

public sealed class SqlConnectionHealthCheck : IHealthCheck
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SqlConnectionHealthCheck> _logger;
    private readonly TaskRiteMetrics _metrics;

    public SqlConnectionHealthCheck(IConfiguration configuration, ILogger<SqlConnectionHealthCheck> logger, TaskRiteMetrics metrics)
    {
        _configuration = configuration;
        _logger = logger;
        _metrics = metrics;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var database = TaskRiteDatabase.Find(_configuration, "Default") ?? TaskRiteDatabase.Find(_configuration, "Dashboard");
        if (database is null)
        {
            _metrics.RecordHealthCheck("sql", "Unhealthy");
            return HealthCheckResult.Unhealthy("No database connection string is configured.");
        }

        try
        {
            await using var connection = database.CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand("SELECT 1");
            command.CommandTimeout = 3;
            await command.ExecuteScalarAsync(cancellationToken);
            _metrics.RecordHealthCheck("sql", "Healthy");
            return HealthCheckResult.Healthy("SQL connection is available.");
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} SQL health check failed.", FailureCode.Of(ex));
            _metrics.RecordHealthCheck("sql", "Unhealthy");
            return HealthCheckResult.Unhealthy("SQL connection failed.");
        }
    }
}
