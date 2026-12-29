using System.Text.Json;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabMergeRequestClient(GitLabProjectConnector projects, IGitLabConnectionStore connections, GitLabTokenOwner tokenOwner) : IGitLabMergeRequestClient
{
    public async Task<List<GitLabMergeRequestListItemDto>> GetMergeRequestsAsync(int productId, int configId, string state)
    {
        var config = await connections.GetProductConfigWithTokenAsync(productId, configId);
        if (config == null)
            return [];

        var project = projects.Open(config);
        using var json = await project.GetJsonAsync($"/merge_requests?state={NormalizeState(state)}&order_by=updated_at&sort=desc&per_page=100");
        if (json == null || json.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return json.RootElement.EnumerateArray()
            .Select(item => GitLabMergeRequestMapper.MapListItem(config, item))
            .OrderByDescending(item => item.UpdatedAt ?? item.CreatedAt ?? DateTime.MinValue)
            .ThenByDescending(item => item.Iid)
            .ToList();
    }

    public async Task<GitLabMergeRequestDetailDto?> GetMergeRequestDetailAsync(int productId, int configId, int mergeRequestIid)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return null;

        var path = MergeRequestPath(mergeRequestIid);
        using var json = await project.GetJsonAsync(path);
        if (json == null)
            return null;

        var detail = GitLabMergeRequestMapper.MapDetail(project.Config, json.RootElement);

        using (var approvals = await project.GetJsonAsync($"{path}/approvals"))
        {
            if (approvals != null)
                await AddApprovalsAsync(project, detail, approvals.RootElement);
        }

        using (var commits = await project.GetJsonAsync($"{path}/commits"))
        {
            if (commits != null)
                detail.Commits = GitLabMergeRequestMapper.MapCommits(commits.RootElement);
        }

        using (var changes = await project.GetJsonAsync($"{path}/changes"))
        {
            if (changes != null)
                detail.Changes = GitLabMergeRequestMapper.MapChanges(changes.RootElement);
        }

        return detail;
    }

    public async Task<GitLabMergeRequestDetailDto?> CreateMergeRequestAsync(int productId, CreateGitLabMergeRequestRequest request)
    {
        var project = await projects.OpenAsync(productId, request.ConfigId);
        if (project == null)
            return null;

        using var json = await project.PostJsonAsync("/merge_requests", new Dictionary<string, string>
        {
            ["source_branch"] = request.SourceBranch.Trim(),
            ["target_branch"] = request.TargetBranch.Trim(),
            ["title"] = request.Title.Trim(),
            ["description"] = request.Description?.Trim() ?? string.Empty,
            ["remove_source_branch"] = request.RemoveSourceBranch ? "true" : "false"
        });
        return json == null ? null : GitLabMergeRequestMapper.MapDetail(project.Config, json.RootElement);
    }

    public async Task<bool> ApproveMergeRequestAsync(int productId, int configId, int mergeRequestIid)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return false;

        using var response = await project.PostAsync($"{MergeRequestPath(mergeRequestIid)}/approve");
        return response.IsSuccessStatusCode;
    }

    public Task<bool> RejectMergeRequestAsync(int productId, int configId, int mergeRequestIid)
        => PutAsync(productId, configId, MergeRequestPath(mergeRequestIid), new() { ["state_event"] = "close" });

    // Without should_remove_source_branch GitLab follows the choice stored on the merge request.
    public Task<bool> MergeMergeRequestAsync(int productId, int configId, int mergeRequestIid)
        => PutAsync(productId, configId, $"{MergeRequestPath(mergeRequestIid)}/merge", []);

    public async Task<List<GitLabDiscussionDto>> GetMergeRequestDiscussionsAsync(int productId, int configId, int mergeRequestIid)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return [];

        using var json = await project.GetJsonAsync($"{MergeRequestPath(mergeRequestIid)}/discussions?per_page=100");
        if (json == null || json.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return json.RootElement.EnumerateArray()
            .Select(GitLabMergeRequestMapper.MapDiscussion)
            .Where(discussion => discussion.Notes.Count > 0)
            .ToList();
    }

    public async Task<GitLabDiscussionDto?> CreateMergeRequestDiscussionAsync(int productId, int configId, int mergeRequestIid, CreateGitLabDiscussionRequest request)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null || string.IsNullOrWhiteSpace(request.Body))
            return null;

        using var json = await project.PostJsonAsync($"{MergeRequestPath(mergeRequestIid)}/discussions", new() { ["body"] = request.Body.Trim() });
        return json == null ? null : GitLabMergeRequestMapper.MapDiscussion(json.RootElement);
    }

    public async Task<GitLabDiscussionNoteDto?> ReplyToDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, CreateGitLabDiscussionRequest request)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null || string.IsNullOrWhiteSpace(request.Body))
            return null;

        using var json = await project.PostJsonAsync(NotesPath(mergeRequestIid, discussionId), new() { ["body"] = request.Body.Trim() });
        return json == null ? null : GitLabMergeRequestMapper.MapNote(json.RootElement);
    }

    public async Task<GitLabDiscussionNoteDto?> ResolveDiscussionAsync(int productId, int configId, int mergeRequestIid, string discussionId, long noteId, bool resolved)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return null;

        using var json = await project.PutJsonAsync($"{NotesPath(mergeRequestIid, discussionId)}/{noteId}", new() { ["resolved"] = resolved ? "true" : "false" });
        return json == null ? null : GitLabMergeRequestMapper.MapNote(json.RootElement);
    }

    // Approvals are given with the token of the connection, so "the current user" is the owner of that token.
    private async Task AddApprovalsAsync(GitLabProject project, GitLabMergeRequestDetailDto detail, JsonElement approvals)
    {
        var approverIds = GitLabMergeRequestMapper.AddApprovals(detail, approvals);
        if (approverIds.Count > 0 && await tokenOwner.FindIdAsync(project) is { } ownerId)
            detail.ApprovedByCurrentUser = approverIds.Contains(ownerId);
    }

    private async Task<bool> PutAsync(int productId, int configId, string path, Dictionary<string, string> form)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return false;

        using var response = await project.PutAsync(path, form);
        return response.IsSuccessStatusCode;
    }

    private static string MergeRequestPath(int mergeRequestIid) => $"/merge_requests/{mergeRequestIid}";

    private static string NotesPath(int mergeRequestIid, string discussionId)
        => $"{MergeRequestPath(mergeRequestIid)}/discussions/{Uri.EscapeDataString(discussionId)}/notes";

    private static string NormalizeState(string? state)
    {
        var normalized = state?.Trim().ToLowerInvariant();
        return normalized is "all" or "closed" or "merged" ? normalized : "opened";
    }
}
