using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Common.Observability;

namespace TaskRite.Api.Infrastructure.Common.Middleware;

public sealed class TaskRiteMetricsMiddleware
{
    private readonly RequestDelegate _next;
    private readonly bool _httpEnabled;

    public TaskRiteMetricsMiddleware(RequestDelegate next, IConfiguration? configuration = null)
    {
        _next = next;
        _httpEnabled = configuration is null || configuration.GetValue<bool>("Observability:Metrics:Enabled");
    }

    public async Task InvokeAsync(HttpContext context, TaskRiteMetrics metrics, SqlPerformanceObserver? sql = null)
    {
        if (context.Request.Path.StartsWithSegments("/metrics"))
        {
            await _next(context);
            return;
        }

        if (!_httpEnabled && sql?.Enabled != true)
        {
            await _next(context);
            return;
        }
        using var sqlRequest = sql?.BeginRequest();
        if (_httpEnabled)
            metrics.RequestStarted();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            if (_httpEnabled)
            {
                metrics.RecordHttpRequest(
                    context.Request.Method,
                    context.Request.Path.Value ?? "/",
                    context.Response.StatusCode,
                    stopwatch.Elapsed.TotalMilliseconds);
                metrics.RecordHttpEndpoint(context, stopwatch.Elapsed.TotalMilliseconds);
                metrics.RequestFinished();
            }
        }
    }
}
