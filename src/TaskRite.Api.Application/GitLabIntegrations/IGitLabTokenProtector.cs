namespace TaskRite.Api.Application.GitLabIntegrations;

public interface IGitLabTokenProtector
{
    // Record-bound operations must never silently fall back to unscoped encryption.
    string Protect(string plaintextToken, int productId, int integrationId, string baseUrl)
        => throw new NotSupportedException("Record-bound GitLab protection is required.");
    string Unprotect(string storedToken, int productId, int integrationId, string baseUrl, byte? protectionVersion)
        => throw new NotSupportedException("Record-bound GitLab protection is required.");
    bool IsCurrent(string storedToken) => false;
    bool IsProtected(string? storedToken);
}
