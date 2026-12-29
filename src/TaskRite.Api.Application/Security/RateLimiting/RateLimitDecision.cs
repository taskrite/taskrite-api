namespace TaskRite.Api.Application.Security.RateLimiting;

public sealed record RateLimitDecision(
    bool IsAllowed,
    int RetryAfterSeconds,
    string PolicyName,
    string KeyHash,
    bool StoreUnavailable = false)
{
    public static RateLimitDecision Allowed(string policyName, string keyHash)
        => new(true, 0, policyName, keyHash);

    public static RateLimitDecision Denied(string policyName, string keyHash, int retryAfterSeconds, bool storeUnavailable = false)
        => new(false, Math.Max(1, retryAfterSeconds), policyName, keyHash, storeUnavailable);
}
