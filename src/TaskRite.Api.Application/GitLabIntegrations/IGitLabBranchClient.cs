using TaskRite.Api.Application.Tasks;

namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>Branches, commits and diffs in GitLab.</summary>
public interface IGitLabBranchClient
{
    Task<List<GitLabBranchDto>> GetBranchesAsync(int productId, int configId);
    Task<List<TaskGitCommitDto>> GetBranchCommitsAsync(int productId, string branchName, int? gitLabConfigId = null);
    Task<List<TaskGitCommitDto>> GetBranchCommitsSinceAsync(int productId, string branchName, string branchStartSha, int? gitLabConfigId = null);
    Task<string?> GetCommitDiffAsync(int productId, string branchName, string sha, int? gitLabConfigId = null);
    Task<GitLabBranchCreateResult?> CreateBranchIfConfiguredAsync(int productId, string branchName, int? gitLabConfigId = null, string? refName = null);

    /// <summary>Works on the given connection snapshot instead of reading the stored connection again.</summary>
    Task<GitLabBranchCreateResult?> CreateBranchWithPinnedConfigAsync(ProductGitIntegrationRecord config, string branchName, string? refName = null);

    /// <inheritdoc cref="CreateBranchWithPinnedConfigAsync"/>
    Task<BranchLookup> LookupBranchWithPinnedConfigAsync(ProductGitIntegrationRecord config, string branchName, CancellationToken ct = default);
}
