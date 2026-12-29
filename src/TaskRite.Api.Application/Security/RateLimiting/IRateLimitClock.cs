namespace TaskRite.Api.Application.Security.RateLimiting;

public interface IRateLimitClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemRateLimitClock : IRateLimitClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
