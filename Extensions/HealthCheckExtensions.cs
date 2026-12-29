using System.Net;
using System.Security.Cryptography;
using System.Text;
using TaskRite.Api.HealthChecks;
using TaskRite.Api.Infrastructure.Common.HealthChecks;

namespace TaskRite.Api.Extensions;

/// <summary>Readiness checks and the rule that keeps the readiness report off the public network.</summary>
public static class HealthCheckExtensions
{
    internal static IServiceCollection AddTaskRiteHealthChecks(this IServiceCollection services)
    {
        services.AddSingleton<IMigrationHistoryVerifier, MigrationHistoryVerifier>();
        services.AddHealthChecks()
            .AddCheck<SqlConnectionHealthCheck>("sql", tags: new[] { "ready" })
            .AddCheck<SchemaMigrationHealthCheck>("schema", tags: new[] { "ready" })
            .AddCheck<RealtimeTopologyHealthCheck>("realtime", tags: new[] { "ready" })
            .AddCheck<OptionalFeatureReadinessCheck>("optional-features", tags: new[] { "ready" });

        return services;
    }

    internal static async Task RestrictReadyHealthEndpoint(HttpContext context, Func<Task> next)
    {
        if (!IsReadyHealthEndpointRestricted(context))
        {
            await next();
            return;
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }

    private static bool IsReadyHealthEndpointRestricted(HttpContext context)
    {
        if (!context.Request.Path.Equals(new PathString("/health/ready"), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        if (configuration.GetValue<bool>("HealthChecks:Ready:AllowPublic"))
        {
            return false;
        }

        var configuredSecret = configuration["HealthChecks:Ready:HeaderSecret"];
        if (!string.IsNullOrWhiteSpace(configuredSecret))
        {
            var headerName = configuration["HealthChecks:Ready:HeaderName"];
            if (string.IsNullOrWhiteSpace(headerName))
                headerName = "X-Health-Check-Secret";

            var providedSecret = context.Request.Headers[headerName].ToString();
            if (FixedTimeEquals(providedSecret, configuredSecret))
            {
                return false;
            }
        }

        return !IsLocalRequest(context);
    }

    private static bool IsLocalRequest(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        if (remoteIp is null)
            return false;
        if (IPAddress.IsLoopback(remoteIp))
            return true;

        var localIp = context.Connection.LocalIpAddress;
        return localIp is not null && remoteIp.Equals(localIp);
    }

    private static bool FixedTimeEquals(string providedValue, string configuredValue)
    {
        var providedBytes = Encoding.UTF8.GetBytes(providedValue ?? string.Empty);
        var configuredBytes = Encoding.UTF8.GetBytes(configuredValue ?? string.Empty);
        return providedBytes.Length == configuredBytes.Length && CryptographicOperations.FixedTimeEquals(providedBytes, configuredBytes);
    }
}
