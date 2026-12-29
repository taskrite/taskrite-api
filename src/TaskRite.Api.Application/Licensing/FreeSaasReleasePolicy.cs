namespace TaskRite.Api.Application.Licensing;

// Current release scope. Reopening paid SaaS requires a reviewed release, not a plan row or feature flag.
public static class FreeSaasReleasePolicy
{
    public const string DisabledMessage = "This capability is not available in the Free SaaS release.";
    public static bool IsFreeSaas(DeploymentMode mode) => mode == DeploymentMode.SaaS;
    public static bool IsDeferredFeature(string feature) => feature.Replace("_", "").Replace("-", "").ToLowerInvariant()
        is "checkout" or "paidsubscription";
}
