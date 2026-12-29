using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace TaskRite.Api.Infrastructure.Calls;

// Existing auth flow remains authoritative. A successful authenticated logout closes calls on all devices.
public sealed class CallLogoutFilter(CallRegistry calls) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var result = await next();
        var path = context.HttpContext.Request.Path.Value;
        if (result.Exception is null && result.Result is OkObjectResult &&
            (string.Equals(path, "/api/auth/logout", StringComparison.OrdinalIgnoreCase) || string.Equals(path, "/api/auth/mobile/logout", StringComparison.OrdinalIgnoreCase)) &&
            int.TryParse(context.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var user))
            await calls.EndUserAsync(user);
    }
}
