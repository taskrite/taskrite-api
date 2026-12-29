namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>Merge requests and their discussions in GitLab. Null or false means GitLab refused, or the connection cannot be used.</summary>
public interface IGitLabMergeRequestClient
{
    Task<List<GitLabMergeRequestListItemDto>> GetMergeRequestsAsync(int productId, int configId, string state);
    Task<GitLabMergeRequestDetailDto?> GetMergeRequestDetailAsync(int productId, int configId, int mergeRequestIid);
    Task<GitLabMergeRequestDetailDto?> CreateMergeRequestAsync(int productId, CreateGitLabMergeRequestRequest request);
    Task<bool> ApproveMergeRequestAsync(int productId, int configId, int mergeRequestIid);
    Task<bool> RejectMergeRequestAsync(int productId, int configId, int mergeRequestIid);
    Task<bool> MergeMergeRequestAsync(int productId, int configId, int mergeRequestIid);
    Task<List<GitLabDiscussionDto>> GetMergeRequestDiscussionsAsync(int productId, int configId, int mergeRequestIid);
    Task<GitLabDiscussionDto?> CreateMergeRequestDiscussionAsync(int productId, int configId, int mergeRequestIid, CreateGitLabDiscussionRequest request);
    Task<GitLabDiscussionNoteDto?> ReplyToDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, CreateGitLabDiscussionRequest request);
    Task<GitLabDiscussionNoteDto?> ResolveDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, long noteId, bool resolved);
}
