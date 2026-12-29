using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlClient.Diagnostics;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Common.Middleware;
using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class MetricsTests
{
    private static IConfiguration Config(bool enabled) => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["Observability:Sql:Enabled"] = enabled.ToString() }).Build();

    [Fact]
    public void Histogram_has_cumulative_buckets_and_aggregates_identical_labels()
    {
        var metrics = new TaskRiteMetrics();
        var context = Context();
        foreach (var ms in new[] { 1d, 11, 1000 })
        {
            metrics.RecordHttpEndpoint(context, ms);
            metrics.RecordHttpRequest("GET", "/api/tasks/33", 200, ms);
        }
        var text = metrics.RenderPrometheusText(false);
        Assert.Contains("# TYPE taskrite_http_endpoint_duration_ms histogram", text);
        Assert.Contains("le=\"10\",method=\"get\",route=\"api/products/{productId:int}/tasks/{taskId:int}\",status=\"2xx\"} 1", text);
        Assert.Contains("le=\"+Inf\",method=\"get\",route=\"api/products/{productId:int}/tasks/{taskId:int}\",status=\"2xx\"} 3", text);
        Assert.Contains("taskrite_http_requests_total{method=\"get\",route=\"/api/tasks\",status=\"2xx\"} 3", text);
        Assert.Contains("status=\"2xx\"} 1012", text);
    }

    [Fact]
    public void Unmatched_paths_query_methods_and_ids_cannot_create_unbounded_series()
    {
        var metrics = new TaskRiteMetrics();
        for (var i = 0; i < 2000; i++)
        {
            var context = new DefaultHttpContext();
            context.Request.Path = "/secret-" + i;
            context.Request.QueryString = new("?token=PRIVATE");
            context.Request.Method = "PRIVATE-" + i;
            context.Response.StatusCode = 200;
            metrics.RecordHttpEndpoint(context, 1);
            metrics.RecordHttpRequest(context.Request.Method, context.Request.Path, 200, 1);
        }
        var text = metrics.RenderPrometheusText(false);
        Assert.DoesNotContain("PRIVATE", text);
        Assert.DoesNotContain("secret", text);
        Assert.Single(text.Split('\n').Where(x => x.StartsWith("taskrite_http_endpoint_duration_ms_count{")));
        Assert.Single(text.Split('\n').Where(x => x.StartsWith("taskrite_http_requests_total{")));
        Assert.Contains("} 2000", text);
    }

    [Fact]
    public void Route_template_registry_has_a_hard_bound()
    {
        var metrics = new TaskRiteMetrics();
        for (var i = 0; i < 700; i++)
            metrics.RecordHttpEndpoint(Context("known/route" + i), 1);
        Assert.Equal(513, metrics.RenderPrometheusText(false).Split('\n').Count(x => x.StartsWith("taskrite_http_endpoint_duration_ms_count{")));
    }

    [Fact]
    public async Task Sql_listener_tracks_commands_open_errors_and_request_activity_without_secrets()
    {
        var metrics = new TaskRiteMetrics();
        using var observer = new SqlPerformanceObserver(metrics, Config(true));
        await observer.StartAsync(default);
        using var listener = new DiagnosticListener("SqlClientDiagnosticListener");
        using var activity = new Activity("fixture-request").Start();
        using (observer.BeginRequest())
        {
            var open = Guid.NewGuid();
            Emit<SqlClientConnectionOpenBefore>(listener, open);
            Emit<SqlClientConnectionOpenAfter>(listener, open);
            var command = Guid.NewGuid();
            Emit<SqlClientCommandBefore>(listener, command);
            Emit<SqlClientCommandAfter>(listener, command);
            var error = Guid.NewGuid();
            Emit<SqlClientCommandBefore>(listener, error);
            Emit<SqlClientCommandError>(listener, error);
        }
        Assert.Equal(2L, activity.GetTagItem("taskrite.sql.command.count"));
        Assert.Equal(1L, activity.GetTagItem("taskrite.sql.connection_open.count"));
        Assert.Equal(1L, activity.GetTagItem("taskrite.sql.error.count"));
        Assert.True((double)activity.GetTagItem("taskrite.sql.command.duration_ms")! >= 0);
        var text = metrics.RenderPrometheusText(false);
        Assert.Contains("taskrite_sql_commands_total{outcome=\"success\"} 1", text);
        Assert.Contains("taskrite_sql_commands_total{outcome=\"error\"} 1", text);
        Assert.Contains("taskrite_sql_connection_open_duration_ms_count{outcome=\"success\"} 1", text);
        Assert.DoesNotContain("PRIVATE", text);
        Assert.DoesNotContain(activity.TraceId.ToString(), text);
        Assert.Contains("category=\"other\",operation=\"command\"", text);
    }

    [Fact]
    public async Task Concurrent_requests_keep_sql_counts_in_their_own_trace()
    {
        var metrics = new TaskRiteMetrics();
        using var observer = new SqlPerformanceObserver(metrics, Config(true));
        await observer.StartAsync(default);
        using var listener = new DiagnosticListener("SqlClientDiagnosticListener");
        await Task.WhenAll(Enumerable.Range(1, 20).Select(n => Task.Run(async () =>
        {
            using var activity = new Activity("fixture").Start();
            using (observer.BeginRequest())
                for (var i = 0; i < n; i++)
                {
                    var id = Guid.NewGuid();
                    Emit<SqlClientCommandBefore>(listener, id);
                    await Task.Yield();
                    Emit<SqlClientCommandAfter>(listener, id);
                }
            Assert.Equal((long)n, activity.GetTagItem("taskrite.sql.command.count"));
        })));
        Assert.Contains("taskrite_sql_commands_total{outcome=\"success\"} 210", metrics.RenderPrometheusText(false));
    }

    [Fact]
    public async Task Disabled_sql_does_not_subscribe_or_create_request_context()
    {
        var metrics = new TaskRiteMetrics();
        using var observer = new SqlPerformanceObserver(metrics, Config(false));
        await observer.StartAsync(default);
        using var listener = new DiagnosticListener("SqlClientDiagnosticListener");
        Assert.Null(observer.BeginRequest());
        // Other tests may have a provider subscriber; this observer still records nothing.
        var id = Guid.NewGuid();
        Emit<SqlClientCommandBefore>(listener, id);
        Emit<SqlClientCommandAfter>(listener, id);
        Assert.DoesNotContain("taskrite_sql_commands", metrics.RenderPrometheusText(false));
    }

    [Fact]
    public async Task Provider_emits_typed_diagnostics_on_closed_connection_command_without_network()
    {
        var metrics = new TaskRiteMetrics();
        using var observer = new SqlPerformanceObserver(metrics, Config(true));
        await observer.StartAsync(default);
        using var connection = new SqlConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "PRIVATE SQL";
        await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteScalarAsync());
        Assert.Contains("taskrite_sql_commands_total{outcome=\"error\"} 1", metrics.RenderPrometheusText(false));
    }

    [Fact]
    public async Task Provider_open_failure_without_connection_string_is_observed_without_network()
    {
        var metrics = new TaskRiteMetrics();
        using var observer = new SqlPerformanceObserver(metrics, Config(true));
        await observer.StartAsync(default);
        using var connection = new SqlConnection();
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.OpenAsync());
        Assert.Contains("taskrite_sql_connection_opens_total{outcome=\"error\"} 1", metrics.RenderPrometheusText(false));
    }

    [Fact]
    public async Task Middleware_finally_records_failed_requests_and_sql_scope_even_when_http_metrics_disabled()
    {
        var metrics = new TaskRiteMetrics();
        using var observer = new SqlPerformanceObserver(metrics, Config(true));
        await observer.StartAsync(default);
        using var listener = new DiagnosticListener("SqlClientDiagnosticListener");
        using var activity = new Activity("failed-request").Start();
        var middleware = new TaskRiteMetricsMiddleware(_ =>
        {
            var id = Guid.NewGuid();
            Emit<SqlClientCommandBefore>(listener, id);
            Emit<SqlClientCommandError>(listener, id, new OperationCanceledException("PRIVATE"));
            throw new InvalidOperationException("fixture failure");
        }, new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(Context(), metrics, observer));
        Assert.Equal(1L, activity.GetTagItem("taskrite.sql.command.count"));
        var text = metrics.RenderPrometheusText(false);
        Assert.Contains("category=\"cancelled\",operation=\"command\"", text);
        Assert.DoesNotContain("taskrite_http_endpoint_duration_ms", text);
        Assert.DoesNotContain("PRIVATE", text);
    }

    internal static void Emit<T>(DiagnosticListener listener, Guid id, Exception? error = null) where T : class
    {
        var type = typeof(T);
        var constructor = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).OrderBy(x => x.GetParameters().Length).First();
        var args = constructor.GetParameters().Select(p => p.ParameterType == typeof(Guid) ? (object)id :
            p.ParameterType == typeof(Guid?) ? id : p.ParameterType == typeof(string) ? "PRIVATE" :
            p.ParameterType == typeof(long) ? Stopwatch.GetTimestamp() : p.ParameterType == typeof(long?) ? null :
            typeof(Exception).IsAssignableFrom(p.ParameterType) ? error ?? new InvalidOperationException("PRIVATE password token email") :
            p.ParameterType == typeof(SqlCommand) ? new SqlCommand("PRIVATE SELECT token") :
            p.ParameterType == typeof(SqlConnection) ? new SqlConnection() : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
        var payload = constructor.Invoke(args);
        listener.Write((string)type.GetField("Name")!.GetValue(null)!, payload);
    }

    private static DefaultHttpContext Context(string template = "api/products/{productId:int}/tasks/{taskId:int}")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Response.StatusCode = 200;
        context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(template), 0, EndpointMetadataCollection.Empty, "fixture"));
        return context;
    }
}
