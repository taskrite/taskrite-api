using System.Globalization;

namespace TaskRite.Api.Application.Security.RateLimiting;

// Each distributed counter admits atomically before credential work. A partial reservation is not refunded.
public static class AuthAttemptBudget
{
    public static RateLimitDimension[] Dimensions(string identifier, string ip)
        => new[]
        {
            new RateLimitDimension("identifier", identifier),
            new RateLimitDimension("ip", ip)
        };

    /// <param name="identifierLimit">
    /// The budget of the identifier over all addresses; the per-address limit when omitted. A higher value keeps someone
    /// who only knows the identifier from locking its owner out.
    /// </param>
    public static async Task<RateLimitDecision> ConsumeAsync(IDistributedRateLimiter limiter, string policy,
        RateLimitDimension[] dimensions, int limit, TimeSpan window, CancellationToken ct, int? identifierLimit = null)
    {
        var ip = dimensions.Where(d => d.Name == "ip").ToArray();
        var identifier = dimensions.Where(d => d.Name == "identifier").ToArray();
        if (ip.Length != 1 || identifier.Length != 1)
            throw new ArgumentException("Authentication budgets require an identifier and IP.");
        var decision = await limiter.ConsumeAsync(policy + ".ip", ip, limit * 6, window, ct);
        if (!decision.IsAllowed)
            return decision;
        // One address is refused by its own budget first, so it cannot spend the budget of the identifier.
        decision = await limiter.ConsumeAsync(policy, dimensions, limit, window, ct);
        if (!decision.IsAllowed)
            return decision;
        return await limiter.ConsumeAsync(policy + ".identifier", identifier, identifierLimit ?? limit, window, ct);
    }

    public static Task<RateLimitDecision> AccountAsync(IDistributedRateLimiter limiter, string policy, int accountId,
        int limit, TimeSpan window, CancellationToken ct) => limiter.ConsumeAsync(policy + ".account",
            new[] { new RateLimitDimension("account", accountId.ToString(CultureInfo.InvariantCulture)) }, limit, window, ct);
}
