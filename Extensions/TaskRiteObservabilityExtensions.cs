using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Extensions;

public static class TaskRiteObservabilityExtensions
{
    // Exports traces and metrics over OTLP when Observability:OpenTelemetry:Enabled=true.
    // Endpoint: Observability:OpenTelemetry:Endpoint (or the standard OTEL_EXPORTER_OTLP_ENDPOINT).
    public static WebApplicationBuilder AddTaskRiteObservability(this WebApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection("Observability:OpenTelemetry");
        if (!section.GetValue<bool>("Enabled"))
            return builder;

        var endpoint = section["Endpoint"];
        Uri? otlpEndpoint = Uri.TryCreate(endpoint, UriKind.Absolute, out var parsed) ? parsed : null;
        var serviceName = section["ServiceName"] ?? "taskrite-api";

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName, serviceVersion: typeof(TaskRiteObservabilityExtensions).Assembly.GetName().Version?.ToString())
                .AddAttributes(new KeyValuePair<string, object>[]
                {
                    new("deployment.environment", builder.Environment.EnvironmentName),
                    new("taskrite.deployment_mode", DeploymentSettings.Mode(builder.Configuration).ToString())
                }))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.RecordException = false; // Exception messages may carry user data.
                    options.Filter = context =>
                        !context.Request.Path.StartsWithSegments("/health") &&
                        !context.Request.Path.StartsWithSegments("/metrics");
                    // Query strings can carry the SignalR access_token and search terms: never export them.
                    // The customer portal carries its access credential as a path segment: export a template instead.
                    options.EnrichWithHttpRequest = (activity, request) =>
                    {
                        activity.SetTag("url.query", null);
                        if (TelemetryPathRedaction.TryRedact(request.Path, out var redacted))
                        {
                            activity.SetTag("url.path", redacted);
                            activity.SetTag("url.full", null);
                            activity.SetTag("http.target", null);
                            activity.DisplayName = $"{request.Method} {redacted}";
                        }
                    };
                    options.EnrichWithHttpResponse = (activity, response) =>
                    {
                        if (TelemetryPathRedaction.TryRedact(response.HttpContext.Request.Path, out var redacted))
                            activity.SetTag("url.path", redacted);
                    };
                })
                .AddHttpClientInstrumentation(options =>
                {
                    options.RecordException = false;
                    options.EnrichWithHttpRequestMessage = (activity, _) => activity.SetTag("url.query", null);
                })
                .AddOtlpExporter(options => { if (otlpEndpoint is not null) options.Endpoint = otlpEndpoint; }))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("TaskRite.*")
                .AddOtlpExporter(options => { if (otlpEndpoint is not null) options.Endpoint = otlpEndpoint; }));

        return builder;
    }
}

/// <summary>Replaces credential-bearing path segments before a request path leaves the process as telemetry.</summary>
public static class TelemetryPathRedaction
{
    private static readonly string[] CredentialPrefixes = { "/api/customer-ticket-portal" };
    public const string Placeholder = "{accessKey}";

    public static bool TryRedact(PathString path, out string redacted)
    {
        redacted = path.Value ?? string.Empty;
        foreach (var prefix in CredentialPrefixes)
        {
            if (!path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase, out var remaining))
                continue;
            var rest = remaining.Value ?? string.Empty;              // "/{secret}/tickets/..."
            var next = rest.IndexOf('/', 1);
            var tail = rest.Length <= 1 ? string.Empty : next < 0 ? string.Empty : rest[next..];
            redacted = rest.Length <= 1 ? prefix + rest : $"{prefix}/{Placeholder}{tail}";
            return true;
        }
        return false;
    }
}
