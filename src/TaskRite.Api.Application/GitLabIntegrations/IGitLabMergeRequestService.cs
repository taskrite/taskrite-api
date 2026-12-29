using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>Code review through GitLab: branches, diffs, merge requests and their discussions, each behind its GitLab permission.</summary>
public interface IGitLabMergeRequestService
{
    Task<OperationResult<string>> GetCommitDiffAsync(int productId, string sha, string branchName, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<GitLabMergeRequestListItemDto>>> GetMergeRequestsAsync(int productId, string state, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<GitLabBranchDto>>> GetBranchesAsync(int productId, int configId, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabMergeRequestDetailDto>> GetMergeRequestDetailAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabMergeRequestDetailDto>> CreateMergeRequestAsync(int productId, CreateGitLabMergeRequestRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabIntegrationSuccessResponseDto>> ApproveMergeRequestAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabIntegrationSuccessResponseDto>> RejectMergeRequestAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabIntegrationSuccessResponseDto>> MergeMergeRequestAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<GitLabDiscussionDto>>> GetMergeRequestDiscussionsAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabDiscussionDto>> CreateMergeRequestDiscussionAsync(int productId, int configId, int mergeRequestIid, CreateGitLabDiscussionRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabDiscussionNoteDto>> ReplyToDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, CreateGitLabDiscussionRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabDiscussionNoteDto>> ResolveDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, long noteId, bool resolved, CancellationToken cancellationToken = default);
}
