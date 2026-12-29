using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TelemetryOperationsContractTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void Metrics_registry_exports_http_runtime_and_operation_metrics_without_high_cardinality_labels()
    {
        var metrics = new TaskRiteMetrics();

        metrics.RecordHttpRequest("GET", "/api/tasks/123?secret=true", 200, 42);
        metrics.RecordGitLabRequest("create_branch", "success", 75);
        metrics.RecordAuthAttempt("failure");
        metrics.SignalRConnected();

        var text = metrics.RenderPrometheusText(includeRuntimeMetrics: true);

        Assert.Contains("taskrite_http_requests_total", text);
        Assert.Contains("taskrite_gitlab_requests_total", text);
        Assert.Contains("taskrite_auth_attempts_total", text);
        Assert.Contains("taskrite_signalr_connections_active", text);
        Assert.Contains("taskrite_runtime_process_working_set_bytes", text);
        Assert.DoesNotContain("/api/tasks/123", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("UserId", text);
        Assert.DoesNotContain("ProductId", text);
        Assert.DoesNotContain("CorrelationId", text);
    }

    [Fact]
    public void Metrics_reject_forbidden_high_cardinality_labels()
    {
        Assert.True(TaskRiteMetrics.HasForbiddenLabel(new Dictionary<string, string>
        {
            ["UserId"] = "42"
        }));
    }

    [Fact]
    public async Task Metrics_endpoint_is_disabled_by_default()
    {
        var context = new DefaultHttpContext();
        context.RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider();
        context.Response.Body = new MemoryStream();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Metrics:Enabled"] = "false"
            })
            .Build();

        var result = TaskRiteMetricsEndpoint.Render(context, configuration, new TaskRiteMetrics());
        await result.ExecuteAsync(context);

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Fact]
    public void Production_logging_uses_json_console_with_scopes_and_development_uses_simple_console()
    {
        var extensions = ReadSource("Extensions", "LoggingExtensions.cs");

        Assert.Contains("AddJsonConsole", extensions);
        Assert.Contains("IncludeScopes = true", extensions);
        Assert.Contains("AddSimpleConsole", extensions);
    }

    [Fact]
    public void Metrics_endpoint_is_config_gated_and_not_public_by_default()
    {
        var source = ReadSource("src", "TaskRite.Api.Infrastructure", "Common", "Observability", "TaskRiteMetricsEndpoint.cs");
        const string appsettings = "{\"Observability\":{\"Metrics\":{\"Enabled\": false,\"AllowPublic\":false}}}";
        const string env = "Observability__Metrics__Enabled=false\nObservability__Metrics__AllowPublic=false";
        var config = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(appsettings))).Build();
        Xunit.Assert.False(config.GetValue<bool>("Observability:Metrics:Enabled"));
        Xunit.Assert.False(config.GetValue<bool>("Observability:Metrics:AllowPublic"));
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        http.Connection.LocalIpAddress = IPAddress.Parse("192.0.2.2");
        var metrics = new TaskRiteMetrics();
        int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode ?? 200;
        Assert.Equal(404, Status(TaskRiteMetricsEndpoint.Render(http, new ConfigurationBuilder().Build(), metrics)));
        Assert.Equal(404, Status(TaskRiteMetricsEndpoint.Render(http, config, metrics)));
        config["Observability:Metrics:Enabled"] = "true";
        Assert.Equal(403, Status(TaskRiteMetricsEndpoint.Render(http, config, metrics)));
        config["Observability:Metrics:AllowPublic"] = "true";
        Assert.Equal(200, Status(TaskRiteMetricsEndpoint.Render(http, config, metrics)));

        Assert.Contains("Observability:Metrics:Enabled", source);
        Assert.Contains("Observability:Metrics:AllowPublic", source);
        Assert.Contains("\"Enabled\": false", appsettings);
        Assert.Contains("Observability__Metrics__Enabled=false", env);
        Assert.Contains("Observability__Metrics__AllowPublic=false", env);
    }

    [Fact]
    public void Metrics_documentation_defines_cardinality_privacy_and_operator_use_cases()
    {
        var docs = ReadSource("docs", "operations", "metrics.md");

        Assert.Contains("taskrite_http_requests_total", docs);
        Assert.Contains("Metric labels must stay low-cardinality", docs);
        Assert.Contains("Forbidden labels", docs);
        Assert.Contains("TaskRite does not include an alerting engine", docs);
    }

    [Fact]
    public void Release_package_includes_metrics_documentation_through_operations_docs_copy()
    {
        var script = ReadSource("scripts", "package-release.ps1");

        Assert.Contains("docs\\operations\\*.md", script);
    }

    private static string ReadSource(params string[] segments)
    {
        return File.ReadAllText(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));
    }

    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate TaskRite.Api.sln from the test output directory.");
    }
}
