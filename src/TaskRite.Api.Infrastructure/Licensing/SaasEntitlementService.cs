using System.Collections.ObjectModel;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Licensing;

namespace TaskRite.Api.Infrastructure.Licensing;

public sealed class SaasEntitlementService : IEntitlementService
{
    private static readonly string[] DefaultEnabledFeatures =
    {
        "Customer_Ticket"
    };

    private readonly HashSet<string> _enabledFeatures;

    public SaasEntitlementService(IConfiguration configuration)
    {
        var configuredFeatures = configuration.GetSection("SaaS:EnabledFeatures").Get<string[]>();
        _enabledFeatures = new HashSet<string>(
            (configuredFeatures is { Length: > 0 } ? configuredFeatures : DefaultEnabledFeatures)
                .Where(feature => !FreeSaasReleasePolicy.IsDeferredFeature(feature)),
            StringComparer.OrdinalIgnoreCase);
    }

    public DeploymentMode Mode => DeploymentMode.SaaS;
    public bool IsEntitlementAvailable => true;

    public IReadOnlyCollection<string> GetFeatures() => _enabledFeatures.ToArray();

    public IReadOnlyDictionary<string, int?> GetLimits() => new ReadOnlyDictionary<string, int?>(new Dictionary<string, int?>());

    public int? GetLimit(string metricKey) => null;

    public bool HasFeature(string feature) => string.IsNullOrWhiteSpace(feature) || _enabledFeatures.Contains(feature);

    public EntitlementCheckResult CheckFeature(string? feature)
    {
        if (string.IsNullOrWhiteSpace(feature) || HasFeature(feature))
            return EntitlementCheckResult.Allowed();
        return EntitlementCheckResult.Denied($"subscription_feature_missing:{feature}");
    }
}





