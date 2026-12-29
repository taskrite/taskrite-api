using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

/// <summary>Finds the GitLab user that a connection's token belongs to.</summary>
public sealed class GitLabTokenOwner(IMemoryCache cache)
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);

    /// <summary>Null when GitLab does not tell. Only a known owner is cached.</summary>
    internal async Task<long?> FindIdAsync(GitLabProject project)
    {
        var cacheKey = CacheKey(project);
        if (cache.TryGetValue(cacheKey, out long cachedId))
            return cachedId;

        using var json = await project.GetTokenOwnerJsonAsync();
        var id = json == null ? 0 : GitLabJson.ReadInt64(json.RootElement, "id");
        if (id <= 0)
            return null;

        return cache.Set(cacheKey, id, CacheDuration);
    }

    // The token is part of the key, as a hash, because a replaced token can belong to another user.
    private static string CacheKey(GitLabProject project)
    {
        var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(project.Config.PersonalAccessToken));
        return $"gitlab-token-owner:{project.Config.BaseUrl}:{Convert.ToHexString(tokenHash)}";
    }
}
