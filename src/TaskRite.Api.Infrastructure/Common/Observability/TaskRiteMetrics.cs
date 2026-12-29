using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace TaskRite.Api.Infrastructure.Common.Observability;

public sealed class TaskRiteMetrics
{
    public static readonly IReadOnlySet<string> ForbiddenLabelNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "UserId",
        "ProductId",
        "TaskId",
        "GitLabConfigId",
        "Url",
        "URL",
        "CorrelationId",
        "Email",
        "Token", "TicketId", "WorkspaceId", "Body", "QueryString", "RequestBody"
    };

    private readonly ConcurrentDictionary<MetricKey, double> _counters = new();
    private readonly ConcurrentDictionary<MetricKey, DurationAggregate> _durations = new();
    private readonly ConcurrentDictionary<MetricKey, Histogram> _histograms = new();
    private readonly HashSet<string> _routes = new(StringComparer.Ordinal);
    private readonly object _routeLock = new();
    // Bounds memory: a route beyond this many distinct templates is counted as "other".
    private const int MaxTrackedRoutes = 512;
    private const int MaxRouteTemplateLength = 300;
    private long _activeRequests;
    private long _activeSignalRConnections;

    public void RequestStarted() => Interlocked.Increment(ref _activeRequests);
    public void RequestFinished() => Interlocked.Decrement(ref _activeRequests);

    public void RecordHttpRequest(string method, string route, int statusCode, double durationMs)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["method"] = MetricLabelValues.Method(method),
            ["route"] = MetricLabelValues.Route(route),
            ["status"] = MetricLabelValues.StatusClass(statusCode)
        };

        Increment("taskrite_http_requests_total", labels);
        RecordDuration("taskrite_http_request_duration_ms", durationMs, labels);
    }

    public void RecordHttpEndpoint(HttpContext context, double durationMs)
    {
        // Only routing-owned templates, never raw paths, URLs, query strings or route values.
        var template = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        var route = "unmatched";
        if (template is { Length: > 0 and <= MaxRouteTemplateLength } && !template.Contains('\n') && !template.Contains('\r'))
        {
            lock (_routeLock)
            {
                if (_routes.Contains(template) || (_routes.Count < MaxTrackedRoutes && _routes.Add(template)))
                    route = template;
                else
                    route = "other";
            }
        }
        RecordHistogram("taskrite_http_endpoint_duration_ms", durationMs, new Dictionary<string, string>
        {
            ["method"] = MetricLabelValues.Method(context.Request.Method),
            ["route"] = route,
            ["status"] = MetricLabelValues.StatusClass(context.Response.StatusCode)
        });
    }

    public void RecordSqlOperation(bool command, double durationMs, Exception? error)
    {
        var cancelled = error is OperationCanceledException;
        var outcome = error is null ? "success" : cancelled ? "cancelled" : "error";
        var labels = new Dictionary<string, string> { ["outcome"] = outcome };
        Increment(command ? "taskrite_sql_commands_total" : "taskrite_sql_connection_opens_total", labels);
        RecordHistogram(command ? "taskrite_sql_command_duration_ms" : "taskrite_sql_connection_open_duration_ms", durationMs, labels);
        if (error is null)
            return;

        var category = cancelled ? "cancelled" : error is DbException ? "sql" : "other";
        Increment("taskrite_sql_errors_total", new Dictionary<string, string>
        {
            ["operation"] = command ? "command" : "open",
            ["category"] = category
        });
    }

    public void RecordSqlTelemetryDrop() => Increment("taskrite_sql_telemetry_dropped_total", new Dictionary<string, string>());

    private void RecordHistogram(string name, double value, IReadOnlyDictionary<string, string> labels)
    {
        if (!double.IsFinite(value))
            return;
        _histograms.GetOrAdd(MetricKey.Create(name, labels), _ => new Histogram()).Record(Math.Max(0, value));
    }

    public void RecordHealthCheck(string name, string status)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["check"] = MetricLabelValues.Text(name),
            ["status"] = MetricLabelValues.Text(status)
        };

        Increment("taskrite_health_checks_total", labels);
        if (!string.Equals(status, "Healthy", StringComparison.OrdinalIgnoreCase))
        {
            Increment("taskrite_health_check_failures_total", new Dictionary<string, string>
            {
                ["check"] = MetricLabelValues.Text(name)
            });
        }
    }

    public void RecordGitLabRequest(string operation, string outcome, double durationMs)
    {
        var labels = new Dictionary<string, string>
        {
            ["operation"] = MetricLabelValues.Text(operation),
            ["outcome"] = MetricLabelValues.Outcome(outcome)
        };
        Increment("taskrite_gitlab_requests_total", labels);
        RecordDuration("taskrite_gitlab_request_duration_ms", durationMs, labels);
    }

    public void RecordAuthAttempt(string outcome)
    {
        Increment("taskrite_auth_attempts_total", new Dictionary<string, string>
        {
            ["outcome"] = MetricLabelValues.Outcome(outcome)
        });
    }

    public void SignalRConnected()
    {
        Interlocked.Increment(ref _activeSignalRConnections);
        Increment("taskrite_signalr_connections_total", new Dictionary<string, string> { ["outcome"] = "connected" });
    }

    public void SignalRDisconnected()
    {
        Interlocked.Decrement(ref _activeSignalRConnections);
        Increment("taskrite_signalr_connections_total", new Dictionary<string, string> { ["outcome"] = "disconnected" });
    }

    public string RenderPrometheusText(bool includeRuntimeMetrics)
    {
        var text = new PrometheusTextWriter();
        text.Line("# HELP taskrite_http_requests_total Total HTTP requests observed by TaskRite.");
        text.Line("# TYPE taskrite_http_requests_total counter");
        foreach (var (key, value) in InStableOrder(_counters))
            text.Sample(key.Name, key.Labels, value);

        foreach (var (key, duration) in InStableOrder(_durations))
        {
            var (count, sum) = duration.Snapshot();
            text.Sample(key.Name + "_count", key.Labels, count);
            text.Sample(key.Name + "_sum", key.Labels, sum);
        }

        foreach (var series in InStableOrder(_histograms).GroupBy(item => item.Key.Name))
        {
            text.Line("# TYPE " + series.Key + " histogram");
            foreach (var (key, histogram) in series)
                RenderHistogram(text, key, histogram);
        }

        text.Sample("taskrite_http_requests_active", Interlocked.Read(ref _activeRequests));
        text.Sample("taskrite_signalr_connections_active", Math.Max(0, Interlocked.Read(ref _activeSignalRConnections)));
        if (includeRuntimeMetrics)
            RenderRuntimeMetrics(text);
        return text.ToString();
    }

    private static void RenderHistogram(PrometheusTextWriter text, MetricKey key, Histogram histogram)
    {
        var (count, sum, buckets) = histogram.Snapshot();
        for (var i = 0; i < buckets.Length; i++)
        {
            var labels = key.Labels.ToDictionary(label => label.Key, label => label.Value);
            labels["le"] = i == Histogram.UpperBounds.Length ? "+Inf" : Histogram.UpperBounds[i].ToString(CultureInfo.InvariantCulture);
            text.Sample(key.Name + "_bucket", labels, buckets[i]);
        }
        text.Sample(key.Name + "_count", key.Labels, count);
        text.Sample(key.Name + "_sum", key.Labels, sum);
    }

    private static void RenderRuntimeMetrics(PrometheusTextWriter text)
    {
        var process = Process.GetCurrentProcess();
        text.Sample("taskrite_runtime_process_working_set_bytes", process.WorkingSet64);
        text.Sample("taskrite_runtime_gc_total_memory_bytes", GC.GetTotalMemory(forceFullCollection: false));
        text.Sample("taskrite_runtime_thread_count", process.Threads.Count);
    }

    private static IEnumerable<KeyValuePair<MetricKey, T>> InStableOrder<T>(IEnumerable<KeyValuePair<MetricKey, T>> series)
        => series.OrderBy(item => item.Key.Name, StringComparer.Ordinal).ThenBy(item => item.Key.LabelText, StringComparer.Ordinal);

    public static bool HasForbiddenLabel(IReadOnlyDictionary<string, string> labels)
        => labels.Keys.Any(ForbiddenLabelNames.Contains);

    private void Increment(string name, IReadOnlyDictionary<string, string> labels)
    {
        ValidateLabels(labels);
        var key = MetricKey.Create(name, labels);
        _counters.AddOrUpdate(key, 1, (_, current) => current + 1);
    }

    private void RecordDuration(string name, double durationMs, IReadOnlyDictionary<string, string> labels)
    {
        ValidateLabels(labels);
        var key = MetricKey.Create(name, labels);
        _durations.GetOrAdd(key, _ => new DurationAggregate()).Record(Math.Max(0, durationMs));
    }

    private static void ValidateLabels(IReadOnlyDictionary<string, string> labels)
    {
        if (HasForbiddenLabel(labels))
        {
            throw new InvalidOperationException("Metric labels must stay low-cardinality and must not include ids, URLs, tokens, or customer data.");
        }
    }
}
