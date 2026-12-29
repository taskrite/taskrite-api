using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.GitLabIntegrations;

public sealed class GitLabMergeRequestService : IGitLabMergeRequestService
{
    private readonly IGitLabPermissionService _gitLabPermissionService;
    private readonly IGitLabConnectionStore _connections;
    private readonly IGitLabBranchClient _branches;
    private readonly IGitLabMergeRequestClient _mergeRequests;

    public GitLabMergeRequestService(
        IGitLabPermissionService gitLabPermissionService,
        IGitLabConnectionStore connections,
        IGitLabBranchClient branches,
        IGitLabMergeRequestClient mergeRequests)
    {
        _gitLabPermissionService = gitLabPermissionService;
        _connections = connections;
        _branches = branches;
        _mergeRequests = mergeRequests;
    }

    public async Task<OperationResult<string>> GetCommitDiffAsync(int productId, string sha, string branchName, CancellationToken cancellationToken = default)
    {
        // The request names no repository, so the newest connection is read. Its own permissions apply, not only the product's.
        var configId = (await _connections.GetProductConfigsAsync(productId)).FirstOrDefault()?.Id;
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.MergeRequestView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<string>();
        if (!GitLabCommitId.IsValid(sha))
            return OperationResult<string>.Validation("Invalid commit ID");

        var diff = configId == null ? null : await _branches.GetCommitDiffAsync(productId, branchName, sha, configId);
        return diff == null
            ? OperationResult<string>.NotFound("The diff was not found or is not accessible.")
            : OperationResult<string>.Success(diff);
    }

    public async Task<OperationResult<IReadOnlyCollection<GitLabMergeRequestListItemDto>>> GetMergeRequestsAsync(int productId, string state, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.GetAuthorizedConfigIdsAsync(productId, GitLabPermissionKeys.MergeRequestView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<GitLabMergeRequestListItemDto>>();

        var items = new List<GitLabMergeRequestListItemDto>();
        foreach (var configId in access.Value ?? Array.Empty<int>())
        {
            items.AddRange(await _mergeRequests.GetMergeRequestsAsync(productId, configId, string.IsNullOrWhiteSpace(state) ? "opened" : state));
        }
        return OperationResult<IReadOnlyCollection<GitLabMergeRequestListItemDto>>.Success(items);
    }

    public async Task<OperationResult<IReadOnlyCollection<GitLabBranchDto>>> GetBranchesAsync(int productId, int configId, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.RepositoryView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<GitLabBranchDto>>();

        var items = await _branches.GetBranchesAsync(productId, configId);
        return OperationResult<IReadOnlyCollection<GitLabBranchDto>>.Success(items);
    }

    public async Task<OperationResult<GitLabMergeRequestDetailDto>> GetMergeRequestDetailAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.MergeRequestView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabMergeRequestDetailDto>();

        var item = await _mergeRequests.GetMergeRequestDetailAsync(productId, configId, mergeRequestIid);
        return item == null
            ? OperationResult<GitLabMergeRequestDetailDto>.NotFound("Merge request not found")
            : OperationResult<GitLabMergeRequestDetailDto>.Success(item);
    }

    public async Task<OperationResult<GitLabMergeRequestDetailDto>> CreateMergeRequestAsync(int productId, CreateGitLabMergeRequestRequest request, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, request?.ConfigId, GitLabPermissionKeys.MergeRequestCreate, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabMergeRequestDetailDto>();

        if (request == null ||
            request.ConfigId <= 0 ||
            string.IsNullOrWhiteSpace(request.SourceBranch) ||
            string.IsNullOrWhiteSpace(request.TargetBranch) ||
            string.IsNullOrWhiteSpace(request.Title))
        {
            return OperationResult<GitLabMergeRequestDetailDto>.Validation("Config, source branch, target branch and title are required");
        }

        var item = await _mergeRequests.CreateMergeRequestAsync(productId, request);
        return item == null
            ? OperationResult<GitLabMergeRequestDetailDto>.Validation("Could not create the merge request")
            : OperationResult<GitLabMergeRequestDetailDto>.Success(item);
    }

    public Task<OperationResult<GitLabIntegrationSuccessResponseDto>> ApproveMergeRequestAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default)
    {
        return CompleteMergeRequestActionAsync(productId, configId, mergeRequestIid, GitLabPermissionKeys.MergeRequestReview,
            _mergeRequests.ApproveMergeRequestAsync, "Merge request approved", "Could not approve the merge request", cancellationToken);
    }

    /// <summary>Rejecting closes the merge request, so the reviewer also needs the permission to close.</summary>
    public async Task<OperationResult<GitLabIntegrationSuccessResponseDto>> RejectMergeRequestAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default)
    {
        var review = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.MergeRequestReview, cancellationToken);
        if (!review.Succeeded)
            return review.ToFailure<GitLabIntegrationSuccessResponseDto>();

        return await CompleteMergeRequestActionAsync(productId, configId, mergeRequestIid, GitLabPermissionKeys.MergeRequestClose,
            _mergeRequests.RejectMergeRequestAsync, "Merge request rejected", "Could not reject the merge request", cancellationToken);
    }

    public Task<OperationResult<GitLabIntegrationSuccessResponseDto>> MergeMergeRequestAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default)
    {
        return CompleteMergeRequestActionAsync(productId, configId, mergeRequestIid, GitLabPermissionKeys.MergeRequestMerge,
            _mergeRequests.MergeMergeRequestAsync, "Merge request merged", "Could not merge the merge request", cancellationToken);
    }

    public async Task<OperationResult<IReadOnlyCollection<GitLabDiscussionDto>>> GetMergeRequestDiscussionsAsync(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.MergeRequestView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<GitLabDiscussionDto>>();

        var items = await _mergeRequests.GetMergeRequestDiscussionsAsync(productId, configId, mergeRequestIid);
        return OperationResult<IReadOnlyCollection<GitLabDiscussionDto>>.Success(items);
    }

    public async Task<OperationResult<GitLabDiscussionDto>> CreateMergeRequestDiscussionAsync(int productId, int configId, int mergeRequestIid, CreateGitLabDiscussionRequest request, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.MergeRequestComment, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabDiscussionDto>();
        if (request == null || string.IsNullOrWhiteSpace(request.Body))
            return OperationResult<GitLabDiscussionDto>.Validation("Comment text is required");

        var item = await _mergeRequests.CreateMergeRequestDiscussionAsync(productId, configId, mergeRequestIid, request);
        return item == null
            ? OperationResult<GitLabDiscussionDto>.Validation("Could not create the discussion")
            : OperationResult<GitLabDiscussionDto>.Success(item);
    }

    public async Task<OperationResult<GitLabDiscussionNoteDto>> ReplyToDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, CreateGitLabDiscussionRequest request, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.MergeRequestComment, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabDiscussionNoteDto>();
        if (request == null || string.IsNullOrWhiteSpace(request.Body))
            return OperationResult<GitLabDiscussionNoteDto>.Validation("Reply text is required");

        var item = await _mergeRequests.ReplyToDiscussionAsync(productId, configId, mergeRequestIid, discussionId, request);
        return item == null
            ? OperationResult<GitLabDiscussionNoteDto>.Validation("Could not create the discussion reply")
            : OperationResult<GitLabDiscussionNoteDto>.Success(item);
    }

    public async Task<OperationResult<GitLabDiscussionNoteDto>> ResolveDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, long noteId, bool resolved, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.MergeRequestReview, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabDiscussionNoteDto>();

        var item = await _mergeRequests.ResolveDiscussionAsync(productId, configId, mergeRequestIid, discussionId, noteId, resolved);
        return item == null
            ? OperationResult<GitLabDiscussionNoteDto>.Validation("Could not update the discussion status")
            : OperationResult<GitLabDiscussionNoteDto>.Success(item);
    }

    private async Task<OperationResult<GitLabIntegrationSuccessResponseDto>> CompleteMergeRequestActionAsync(
        int productId,
        int configId,
        int mergeRequestIid,
        string requiredPermission,
        Func<int, int, int, Task<bool>> action,
        string successMessage,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, requiredPermission, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabIntegrationSuccessResponseDto>();

        var success = await action(productId, configId, mergeRequestIid);
        if (!success)
            return OperationResult<GitLabIntegrationSuccessResponseDto>.Validation(failureMessage);

        return OperationResult<GitLabIntegrationSuccessResponseDto>.Success(new GitLabIntegrationSuccessResponseDto
        {
            Success = true,
            Message = successMessage
        });
    }
}
