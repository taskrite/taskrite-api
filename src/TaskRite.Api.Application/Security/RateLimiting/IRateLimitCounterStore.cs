namespace TaskRite.Api.Application.Security.RateLimiting;

public interface IRateLimitCounterStore
{
    Task<RateLimitCounterSnapshot?> GetAsync(string keyHash, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<RateLimitCounterSnapshot> IncrementAsync(string keyHash, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken = default);
    Task ClearAsync(string keyHash, CancellationToken cancellationToken = default);
}

public sealed record RateLimitCounterSnapshot(int Count, DateTimeOffset ExpiresAt);
