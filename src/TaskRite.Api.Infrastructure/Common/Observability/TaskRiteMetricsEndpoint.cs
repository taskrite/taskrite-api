using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Infrastructure.Common.Observability;

public static class TaskRiteMetricsEndpoint
{
    public static IResult Render(HttpContext context, IConfiguration configuration, TaskRiteMetrics metrics)
    {
        if (!configuration.GetValue<bool>("Observability:Metrics:Enabled"))
        {
            return Results.NotFound();
        }

        var allowPublic = configuration.GetValue<bool>("Observability:Metrics:AllowPublic");
        if (!allowPublic && !IsLocalRequest(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var includeRuntime = configuration.GetValue("Observability:Metrics:IncludeRuntime", true);
        return Results.Text(metrics.RenderPrometheusText(includeRuntime), "text/plain; version=0.0.4; charset=utf-8");
    }

    private static bool IsLocalRequest(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        var localIp = context.Connection.LocalIpAddress;
        return remoteIp is null || localIp is null || remoteIp.Equals(localIp) || IPAddress.IsLoopback(remoteIp);
    }
}
