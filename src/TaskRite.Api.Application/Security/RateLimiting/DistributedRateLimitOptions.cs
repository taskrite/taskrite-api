namespace TaskRite.Api.Application.Security.RateLimiting;

public sealed class DistributedRateLimitOptions
{
    public const string SectionName = "Security:RateLimiting";

    public bool Enabled { get; set; } = true;
    public bool DenyOnStoreFailure { get; set; } = true;
    public int StoreFailureRetryAfterSeconds { get; set; } = 60;
    public Dictionary<string, RateLimitPolicyOptions> Policies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class RateLimitPolicyOptions
{
    public int PermitLimit { get; set; }
    public int WindowSeconds { get; set; }
}
