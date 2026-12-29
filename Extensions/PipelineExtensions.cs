using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common;
using TaskRite.Api.Infrastructure.Common.HealthChecks;
using TaskRite.Api.Infrastructure.Common.Middleware;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Licensing;
using TaskRite.Api.Middleware;

namespace TaskRite.Api.Extensions;

/// <summary>The request pipeline and the endpoints. The order of the middleware is part of the security model.</summary>
public static class PipelineExtensions
{
    public static WebApplication UseTaskRiteApiPipeline(this WebApplication app)
    {
        // Last-resort handler for paths outside /api (hubs, health, metrics). /api errors are already
        // captured by AdminErrorEventCaptureMiddleware; both return the same body without exception details.
        app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.Headers.CacheControl = "no-store";
            var problem = ApiProblems.Create(StatusCodes.Status500InternalServerError, null, context, useErrorMember: true);
            await context.Response.WriteAsJsonAsync(problem, (JsonSerializerOptions?)null, ApiProblems.ContentType);
        }));
        app.UseForwardedHeaders();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseWhen(context => !HttpExtensions.IsCompressionExcluded(context.Request.Path), branch => branch.UseResponseCompression());

        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }

        var storagePaths = new FileStoragePaths(app.Configuration, app.Environment);
        Directory.CreateDirectory(storagePaths.AvatarRoot);
        // Private avatars, including legacy URLs, are served by PrivateAvatarController after authentication.
        // Never let the default wwwroot provider bypass private avatar authorization.
        app.UseWhen(context => !context.Request.Path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase),
            branch => branch.UseStaticFiles());
        app.UseRouting();
        app.UseCors("AllowFrontend");
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseMiddleware<AdminErrorEventCaptureMiddleware>();
        app.UseMiddleware<SlowRequestLoggingMiddleware>();
        app.UseMiddleware<TaskRiteMetricsMiddleware>();
        app.UseMiddleware<RetiredApiRoutesMiddleware>();
        app.Use(HealthCheckExtensions.RestrictReadyHealthEndpoint);
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<FreeSaasReleaseMiddleware>();
        app.UseMiddleware<AccountScopeMiddleware>();
        app.UseMiddleware<FeatureEntitlementMiddleware>();

        return app.MapTaskRiteEndpoints();
    }

    // Shared by production and the isolated route-catalog host. Mapping does not
    // initialize repositories, hosted workers, schema or external connections.
    public static WebApplication MapTaskRiteEndpoints(this WebApplication app)
    {
        app.MapControllers();
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("live"),
            ResponseWriter = HealthCheckResponseWriter.WriteMinimalJsonAsync
        }).AllowAnonymous();
        // Access is gated by RestrictReadyHealthEndpoint (local or header secret), not by JWT.
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready") || check.Tags.Contains("live"),
            ResponseWriter = HealthCheckResponseWriter.WriteMinimalJsonAsync
        }).AllowAnonymous();
        // Routed endpoint (not a middleware branch) so the authorization fallback can be opted out of;
        // TaskRiteMetricsEndpoint.Render enforces Enabled/AllowPublic/local-request itself.
        app.Map("/metrics", async context =>
        {
            var result = TaskRiteMetricsEndpoint.Render(
                context,
                context.RequestServices.GetRequiredService<IConfiguration>(),
                context.RequestServices.GetRequiredService<TaskRiteMetrics>());
            await result.ExecuteAsync(context);
        }).WithDisplayName("Metrics").AllowAnonymous();
        app.MapHub<GeneralHub>("/generalHub", options => options.CloseOnAuthenticationExpiration = true);

        return app;
    }
}
