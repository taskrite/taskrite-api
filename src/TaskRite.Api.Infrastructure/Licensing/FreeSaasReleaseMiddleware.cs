using Microsoft.AspNetCore.Http;
using TaskRite.Api.Application.Licensing;

namespace TaskRite.Api.Infrastructure.Licensing;

public sealed class FreeSaasReleaseMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IEntitlementService entitlements)
    {
        var path = context.Request.Path;
        if (FreeSaasReleasePolicy.IsFreeSaas(entitlements.Mode) && (
            path.StartsWithSegments("/api/checkout", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/billing/profiles", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/billing/payment-providers", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/billing/change-plan", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/billing/payment-callback", StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new { message = FreeSaasReleasePolicy.DisabledMessage }, context.RequestAborted);
            return;
        }
        await next(context);
    }
}
