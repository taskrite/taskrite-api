using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Observability;

namespace TaskRite.Api.Infrastructure.Common.Middleware;

public sealed class AdminErrorEventCaptureMiddleware
{
    private const string ExpectedUnavailableKey = "TaskRite.AdminErrors.ExpectedUnavailable";

    /// <summary>
    /// Marks a 503 as a known, designed degradation (e.g. an optional subsystem whose schema is not deployed
    /// yet). Such responses are still returned to the client but are not recorded as admin error events,
    /// so the error feed only shows real failures.
    /// </summary>
    public static void MarkExpectedUnavailable(HttpContext context) => context.Items[ExpectedUnavailableKey] = true;

    internal static bool IsExpectedUnavailable(HttpContext context) =>
        context.Response.StatusCode == StatusCodes.Status503ServiceUnavailable
        && context.Items.TryGetValue(ExpectedUnavailableKey, out var marked) && marked is true;

    private readonly RequestDelegate _next;
    private readonly ILogger<AdminErrorEventCaptureMiddleware> _logger;
    private readonly AdminErrorEventStore _store;

    public AdminErrorEventCaptureMiddleware(
        RequestDelegate next,
        IConfiguration configuration,
        ILogger<AdminErrorEventCaptureMiddleware> logger)
    {
        _next = next;
        _logger = logger;
        _store = new AdminErrorEventStore(configuration, logger);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!ShouldCapture(context))
        {
            await _next(context);
            return;
        }

        try
        {
            await _next(context);

            // A client that went away (RequestAborted) is not a server failure; neither is a marked 503.
            if (context.Response.StatusCode >= StatusCodes.Status500InternalServerError
                && !IsExpectedUnavailable(context)
                && !context.RequestAborted.IsCancellationRequested)
            {
                await WriteAsync(context, context.Response.StatusCode, $"HTTP {context.Response.StatusCode}", context.RequestAborted);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await WriteAsync(context, StatusCodes.Status500InternalServerError, FailureCode.Of(ex), CancellationToken.None);
            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(ApiProblems.Create(StatusCodes.Status500InternalServerError, null, context, useErrorMember: true), (JsonSerializerOptions?)null, ApiProblems.ContentType);
        }
    }

    private static bool ShouldCapture(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        return path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/api/admin/overview", StringComparison.OrdinalIgnoreCase);
    }

    private async Task WriteAsync(HttpContext context, int statusCode, string message, CancellationToken cancellationToken)
    {
        message = "capture:v1|" + message;
        var endpoint = BuildEndpoint(context);
        var area = ResolveArea(endpoint);
        var traceId = context.TraceIdentifier;

        _logger.LogError(
            "Admin error event captured. Area={Area}, Method={Method}, Endpoint={Endpoint}, StatusCode={StatusCode}, TraceId={TraceId}, Message={Message}",
            area,
            context.Request.Method,
            endpoint,
            statusCode,
            traceId,
            message);

        await _store.TryWriteAsync(new AdminErrorEventRecord(
            area,
            endpoint,
            context.Request.Method,
            statusCode,
            message,
            traceId), cancellationToken);
    }

    private static string ResolveArea(string endpoint)
    {
        var parts = endpoint.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase))
        {
            return parts[1];
        }

        return "api";
    }

    private static string BuildEndpoint(HttpContext context)
    {
        // A route template excludes query values and token-bearing path parameters.
        return (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "/api/[unmatched]";
    }
}
