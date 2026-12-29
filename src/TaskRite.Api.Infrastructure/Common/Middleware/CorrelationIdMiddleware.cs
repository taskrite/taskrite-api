using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace TaskRite.Api.Infrastructure.Common.Middleware;

public sealed class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-ID";
    public const int MaxCorrelationIdLength = 100;

    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = NewCorrelationId();
        context.TraceIdentifier = correlationId;
        context.Items[HeaderName] = correlationId;
        Activity.Current?.SetTag("CorrelationId", correlationId);
        context.Response.Headers[HeaderName] = correlationId;

        using (_logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = correlationId,
            ["RequestMethod"] = context.Request.Method,
            ["RequestPath"] = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "[unmatched]",
            ["UserId"] = ResolveUserId(context)
        }))
        {
            await _next(context);
        }
    }

    public static bool IsSafeCorrelationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxCorrelationIdLength)
            return false;

        foreach (var c in trimmed)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ':')
            {
                continue;
            }

            return false;
        }

        return true;
    }

    // Incoming headers, traceparent included, are client-controlled, so the support ID is always generated here.
    private static string NewCorrelationId() => Guid.NewGuid().ToString("N");

    private static string? ResolveUserId(HttpContext context)
    {
        return context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? context.User.FindFirst("sub")?.Value;
    }
}
