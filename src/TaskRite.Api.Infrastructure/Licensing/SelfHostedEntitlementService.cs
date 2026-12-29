using System.Collections.ObjectModel;
using TaskRite.Api.Application.Licensing;

namespace TaskRite.Api.Infrastructure.Licensing;

/// <summary>Self-hosted (Enterprise) installations have every feature and no limits.</summary>
public sealed class SelfHostedEntitlementService : IEntitlementService
{
    private static readonly string[] Features = { "Customer_Ticket" };

    public DeploymentMode Mode => DeploymentMode.Enterprise;
    public bool IsEntitlementAvailable => true;
    public IReadOnlyCollection<string> GetFeatures() => Features;
    public IReadOnlyDictionary<string, int?> GetLimits() => ReadOnlyDictionary<string, int?>.Empty;
    public int? GetLimit(string metricKey) => null;
    public EntitlementCheckResult CheckFeature(string? feature) => EntitlementCheckResult.Allowed();
}
