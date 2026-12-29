using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace TaskRite.Api.Infrastructure.Common.Middleware;

public sealed class SlowRequestLoggingMiddleware
{
    private const int SlowRequestThresholdMs = 1000;
    private readonly RequestDelegate _next;
    private readonly ILogger<SlowRequestLoggingMiddleware> _logger;

    public SlowRequestLoggingMiddleware(RequestDelegate next, ILogger<SlowRequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var isHubConnect = HttpMethods.IsConnect(context.Request.Method) && path.Contains("/generalHub", StringComparison.OrdinalIgnoreCase);
        var shouldMeasure = !isHubConnect && path.StartsWith("/api", StringComparison.OrdinalIgnoreCase);

        if (!shouldMeasure)
        {
            await _next(context);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            if (stopwatch.ElapsedMilliseconds >= SlowRequestThresholdMs)
            {
                _logger.LogWarning(
                    "Slow HTTP request. Method={Method}, Path={Path}, StatusCode={StatusCode}, ElapsedMs={ElapsedMs}, CorrelationId={CorrelationId}",
                    context.Request.Method,
                    (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "[unmatched]",
                    context.Response.StatusCode,
                    stopwatch.ElapsedMilliseconds,
                    context.TraceIdentifier);
            }
        }
    }
}
