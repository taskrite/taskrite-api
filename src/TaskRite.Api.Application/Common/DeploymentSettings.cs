using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Licensing;

namespace TaskRite.Api.Application.Common;

/// <summary>Reads the deployment mode: one shared SaaS installation, or one customer's own server.</summary>
public static class DeploymentSettings
{
    /// <summary>Enterprise when the setting is missing. An unknown value stops the start instead of picking a mode.</summary>
    public static DeploymentMode Mode(IConfiguration configuration)
    {
        var value = configuration["Deployment:Mode"]?.Trim();
        if (string.IsNullOrEmpty(value) || value.Equals(nameof(DeploymentMode.Enterprise), StringComparison.OrdinalIgnoreCase))
            return DeploymentMode.Enterprise;
        if (value.Equals(nameof(DeploymentMode.SaaS), StringComparison.OrdinalIgnoreCase))
            return DeploymentMode.SaaS;
        throw new InvalidOperationException("Deployment:Mode must be 'Enterprise' or 'SaaS'.");
    }

    public static bool IsSaaS(IConfiguration configuration) => Mode(configuration) == DeploymentMode.SaaS;
}
