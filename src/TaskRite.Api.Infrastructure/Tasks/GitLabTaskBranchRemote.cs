using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class GitLabTaskBranchRemote(IGitLabBranchClient gitLab) : ITaskBranchRemote
{
    public async Task<TaskBranchRemoteOutcome> CreateAsync(ProductGitIntegrationRecord pinnedConfig, string branchName)
    {
        // The protected GitLab client receives the immutable config snapshot, not a second mutable config lookup.
        var result = await gitLab.CreateBranchWithPinnedConfigAsync(pinnedConfig, branchName);
        if (result?.Success == true && result.RemoteBranchCreated && result.RemoteOutcome == "CreatedIdentityVerified" && result.BranchName == branchName && !string.IsNullOrWhiteSpace(result.StartSha))
            return new("Succeeded", result.StartSha, result.RemoteBranchCreated);
        return new(result?.RemoteOutcome == "Rejected" ? "Rejected" : "Unknown");
    }
}
