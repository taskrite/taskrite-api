namespace TaskRite.Api.Application.Security.RateLimiting;

public sealed record RateLimitDimension(string Name, string? Value);
