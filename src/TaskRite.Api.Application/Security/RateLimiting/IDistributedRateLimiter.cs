namespace TaskRite.Api.Application.Security.RateLimiting;

public interface IDistributedRateLimiter
{
    Task<RateLimitDecision> CheckAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        int permitLimit,
        TimeSpan window,
        CancellationToken cancellationToken = default);

    Task<RateLimitDecision> ConsumeAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        int permitLimit,
        TimeSpan window,
        CancellationToken cancellationToken = default);

    Task ClearAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        CancellationToken cancellationToken = default);
}
