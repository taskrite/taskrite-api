using TaskRite.Api.Application.Licensing;

namespace TaskRite.Api.Middleware;

/// <summary>Refuses requests to a feature that the current deployment does not include.</summary>
public sealed class FeatureEntitlementMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IEntitlementService entitlements)
    {
        var result = entitlements.CheckFeature(RequiredFeature(context.Request.Path));
        if (!result.IsAllowed)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync(result.Reason ?? "entitlement_denied", context.RequestAborted);
            return;
        }

        await next(context);
    }

    private static string? RequiredFeature(PathString path)
    {
        var value = path.Value ?? string.Empty;
        return value.StartsWith("/api/customer-ticket-portal", StringComparison.OrdinalIgnoreCase)
            || value.Contains("/customer-ticketing", StringComparison.OrdinalIgnoreCase)
            ? "Customer_Ticket"
            : null;
    }
}
