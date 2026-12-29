using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class RabbitMqHealthCheck : IHealthCheck
{
    private readonly RabbitMqConnection _connection;
    private readonly IConsumerReadiness[] _consumers;

    public RabbitMqHealthCheck(RabbitMqConnection connection, IEnumerable<IHostedService> hostedServices)
    {
        _connection = connection;
        _consumers = hostedServices.OfType<IConsumerReadiness>().ToArray();
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // The consumers reconnect on their own; the check only reports what they reached.
        if (!_connection.IsOpen)
            return Task.FromResult(HealthCheckResult.Unhealthy("RabbitMQ connection is closed."));

        var waiting = _consumers.Where(consumer => !consumer.IsConsumerActive).Select(consumer => consumer.WorkerName).ToArray();
        return Task.FromResult(waiting.Length == 0
            ? HealthCheckResult.Healthy("RabbitMQ connection is open and every consumer is subscribed.")
            : HealthCheckResult.Unhealthy($"RabbitMQ consumers are not subscribed: {string.Join(", ", waiting)}."));
    }
}

