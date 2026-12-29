using TaskRite.Api.Application;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Infrastructure;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Common.Hosting;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Extensions;

/// <summary>Registers the services of the web host and of the application and infrastructure layers.</summary>
public static class ServiceRegistrationExtensions
{
    public static IServiceCollection AddTaskRiteCoreServices(this IServiceCollection services, IConfiguration configuration, IWebHostBuilder webHost)
    {
        services.AddTaskRiteDataProtection(configuration);
        services.AddHttpClient();
        services.AddTaskRiteGitLabHttpClient();
        services.AddTaskRiteRealtime(configuration);
        services.AddSingleton<TaskRiteMetrics>();
        services.AddSingleton<SqlPerformanceObserver>();
        services.AddHostedService(sp => sp.GetRequiredService<SqlPerformanceObserver>());
        services.AddTaskRiteMessaging(configuration);
        services.AddTaskRiteHealthChecks();
        services.AddTaskRiteRequestLimits(webHost);
        services.AddTaskRiteControllers();
        services.AddEndpointsApiExplorer();
        services.AddHttpContextAccessor();
        services.AddSingleton<JwtTokenService>();
        services.AddSingleton<IAuthTokenService, JwtTokenService>();
        services.AddMemoryCache();
        services.AddTaskRiteResponseCompression();

        return services;
    }

    public static IServiceCollection AddTaskRiteApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddTaskRiteApplicationLayer();
        services.AddTaskRiteInfrastructureLayer(configuration);

        return services;
    }
}
