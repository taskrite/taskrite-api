using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

/// <summary>
/// Validates the GitLab key ring on first credential use instead of at construction.
/// The GitLab connection store is a dependency of task endpoints, so checking the key earlier
/// would turn every task request into a 500 when the key is invalid or missing.
/// Production still fails fast at startup through ConfigurationGuard.
/// </summary>
public sealed class DeferredGitLabTokenProtector(IConfiguration configuration) : IGitLabTokenProtector
{
    private readonly Lazy<GitLabTokenProtector> _inner = new(() => new GitLabTokenProtector(configuration));

    public string Protect(string plaintextToken, int productId, int integrationId, string baseUrl)
        => _inner.Value.Protect(plaintextToken, productId, integrationId, baseUrl);

    public string Unprotect(string storedToken, int productId, int integrationId, string baseUrl, byte? protectionVersion)
        => _inner.Value.Unprotect(storedToken, productId, integrationId, baseUrl, protectionVersion);

    public bool IsCurrent(string storedToken) => _inner.Value.IsCurrent(storedToken);

    public bool IsProtected(string? storedToken) => GitLabTokenProtector.HasProtectedFormat(storedToken);
}
