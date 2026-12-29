using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Security.RateLimiting;

public sealed class DistributedRateLimiter : IDistributedRateLimiter
{
    private readonly IRateLimitCounterStore _store;
    private readonly IRateLimitClock _clock;
    private readonly IOptionsMonitor<DistributedRateLimitOptions> _options;
    private readonly ILogger<DistributedRateLimiter> _logger;

    public DistributedRateLimiter(
        IRateLimitCounterStore store,
        IRateLimitClock clock,
        IOptionsMonitor<DistributedRateLimitOptions> options,
        ILogger<DistributedRateLimiter> logger)
    {
        _store = store;
        _clock = clock;
        _options = options;
        _logger = logger;
    }

    public async Task<RateLimitDecision> CheckAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        int permitLimit,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        var policy = ResolvePolicy(policyName, permitLimit, window);
        var keyHash = BuildKeyHash(policyName, dimensions);
        if (!_options.CurrentValue.Enabled)
            return RateLimitDecision.Allowed(policyName, keyHash);

        try
        {
            var snapshot = await _store.GetAsync(keyHash, _clock.UtcNow, cancellationToken);
            if (snapshot == null || snapshot.Count < policy.PermitLimit)
                return RateLimitDecision.Allowed(policyName, keyHash);
            return RateLimitDecision.Denied(policyName, keyHash, RetryAfter(snapshot.ExpiresAt));
        }
        catch (Exception ex)
        {
            return HandleStoreFailure(policyName, keyHash, ex);
        }
    }

    public async Task<RateLimitDecision> ConsumeAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        int permitLimit,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        var policy = ResolvePolicy(policyName, permitLimit, window);
        var keyHash = BuildKeyHash(policyName, dimensions);
        if (!_options.CurrentValue.Enabled)
            return RateLimitDecision.Allowed(policyName, keyHash);

        try
        {
            var snapshot = await _store.IncrementAsync(keyHash, _clock.UtcNow, policy.Window, cancellationToken);
            if (snapshot.Count <= policy.PermitLimit)
                return RateLimitDecision.Allowed(policyName, keyHash);
            return RateLimitDecision.Denied(policyName, keyHash, RetryAfter(snapshot.ExpiresAt));
        }
        catch (Exception ex)
        {
            return HandleStoreFailure(policyName, keyHash, ex);
        }
    }

    public async Task ClearAsync(
        string policyName,
        IEnumerable<RateLimitDimension> dimensions,
        CancellationToken cancellationToken = default)
    {
        var keyHash = BuildKeyHash(policyName, dimensions);
        if (!_options.CurrentValue.Enabled)
            return;

        try
        {
            await _store.ClearAsync(keyHash, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} RateLimitClearFailed Policy={PolicyName} KeyHashPrefix={KeyHashPrefix}", FailureCode.Of(ex), policyName, KeyHashPrefix(keyHash));
        }
    }

    private RateLimitDecision HandleStoreFailure(string policyName, string keyHash, Exception ex)
    {
        var options = _options.CurrentValue;
        _logger.LogError("FailureType={FailureType} RateLimitStoreUnavailable Policy={PolicyName} KeyHashPrefix={KeyHashPrefix}", FailureCode.Of(ex), policyName, KeyHashPrefix(keyHash));
        return options.DenyOnStoreFailure
            ? RateLimitDecision.Denied(policyName, keyHash, Math.Max(1, options.StoreFailureRetryAfterSeconds), storeUnavailable: true)
            : RateLimitDecision.Allowed(policyName, keyHash);
    }

    private (int PermitLimit, TimeSpan Window) ResolvePolicy(string policyName, int permitLimit, TimeSpan window)
    {
        var options = _options.CurrentValue;
        if (options.Policies.TryGetValue(policyName, out var configured))
        {
            if (configured.PermitLimit > 0)
                permitLimit = configured.PermitLimit;
            if (configured.WindowSeconds > 0)
                window = TimeSpan.FromSeconds(configured.WindowSeconds);
        }

        return (Math.Clamp(permitLimit, 1, 100_000), window <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : window);
    }

    private int RetryAfter(DateTimeOffset expiresAt)
        => Math.Max(1, (int)Math.Ceiling((expiresAt - _clock.UtcNow).TotalSeconds));

    private static string BuildKeyHash(string policyName, IEnumerable<RateLimitDimension> dimensions)
    {
        var canonical = new StringBuilder(policyName.Trim().ToLowerInvariant());
        foreach (var dimension in dimensions.OrderBy(dimension => dimension.Name, StringComparer.Ordinal))
        {
            canonical.Append('|')
                .Append(dimension.Name.Trim().ToLowerInvariant())
                .Append('=')
                .Append((dimension.Value ?? string.Empty).Trim().ToLowerInvariant());
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
    }

    private static string KeyHashPrefix(string keyHash)
        => keyHash.Length <= 12 ? keyHash : keyHash[..12];
}
