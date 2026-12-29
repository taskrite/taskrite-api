using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace TaskRite.Api.Infrastructure.Calls;

public static class CallRegistration
{
    public static IServiceCollection AddTaskRiteCalls(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(CallOptions.Read(configuration));
        services.AddSingleton(CallQuotaOptions.Read(configuration));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<CallQuotaPolicy>();
        services.AddHttpClient("CallAnalytics", client => client.Timeout = TimeSpan.FromSeconds(10)).RemoveAllLoggers();
        services.AddSingleton<ICloudflareUsageClient, CloudflareUsageClient>();
        services.AddHttpClient("CallTurn", client => client.Timeout = TimeSpan.FromSeconds(10))
            // Default HttpClient diagnostics log request URLs (which contain the permanent key id).
            .RemoveAllLoggers();
        services.AddSingleton<ITurnClient, CloudflareTurnClient>();
        services.AddSingleton<CallRegistry>();
        services.AddScoped<ICallAccess, CallAccess>();
        services.Configure<MvcOptions>(options => options.Filters.Add<CallLogoutFilter>());
        services.AddHostedService<CallCleanup>();
        services.AddHostedService<CallQuotaWorker>();
        return services;
    }
}
