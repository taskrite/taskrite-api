namespace TaskRite.Api.Application.Licensing;

public enum DeploymentMode
{
    Enterprise,
    SaaS
}

public sealed record EntitlementCheckResult(bool IsAllowed, string? Reason = null)
{
    public static EntitlementCheckResult Allowed() => new(true);
    public static EntitlementCheckResult Denied(string reason) => new(false, reason);
}

public interface IEntitlementService
{
    DeploymentMode Mode { get; }
    bool IsEntitlementAvailable { get; }
    IReadOnlyCollection<string> GetFeatures();
    IReadOnlyDictionary<string, int?> GetLimits();
    int? GetLimit(string metricKey);
    EntitlementCheckResult CheckFeature(string? feature);
}
