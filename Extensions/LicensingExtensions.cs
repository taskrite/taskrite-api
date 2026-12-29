using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Infrastructure.Licensing;

namespace TaskRite.Api.Extensions;

/// <summary>Chooses the entitlement rules for the deployment mode.</summary>
public static class LicensingExtensions
{
    public static IServiceCollection AddTaskRiteLicensing(this IServiceCollection services, IConfiguration configuration)
    {
        if (DeploymentSettings.IsSaaS(configuration))
            services.AddSingleton<IEntitlementService, SaasEntitlementService>();
        else
            services.AddSingleton<IEntitlementService, SelfHostedEntitlementService>();

        return services;
    }
}
