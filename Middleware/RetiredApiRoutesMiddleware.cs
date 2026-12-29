namespace TaskRite.Api.Middleware;

// Tombstone only: no endpoint/Swagger registration, credential resolution or data access.
public sealed class RetiredApiRoutesMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.Equals(new PathString("/api/admin/overview"), StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status410Gone;
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        }
        return next(context);
    }
}
