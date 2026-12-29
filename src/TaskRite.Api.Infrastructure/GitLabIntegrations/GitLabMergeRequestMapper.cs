using System.Text.Json;
using TaskRite.Api.Application.GitLabIntegrations;
using static TaskRite.Api.Infrastructure.GitLabIntegrations.GitLabJson;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

internal static class GitLabMergeRequestMapper
{
    public static GitLabMergeRequestListItemDto MapListItem(ProductGitIntegrationRecord config, JsonElement item)
        => FillListFields(new GitLabMergeRequestListItemDto(), config, item);

    public static GitLabMergeRequestDetailDto MapDetail(ProductGitIntegrationRecord config, JsonElement item)
    {
        var pipeline = ReadObject(item, "pipeline");
        return FillListFields(new GitLabMergeRequestDetailDto
        {
            DetailedMergeStatus = GetString(item, "detailed_merge_status"),
            HasConflicts = ReadBoolean(item, "has_conflicts"),
            BlockingDiscussionsResolved = ReadBoolean(item, "blocking_discussions_resolved"),
            ShouldRemoveSourceBranch = ReadBoolean(item, "should_remove_source_branch"),
            MergeWhenPipelineSucceeds = ReadText(item, "merge_when_pipeline_succeeds"),
            MergedAt = GetString(item, "merged_at"),
            ClosedAt = GetString(item, "closed_at"),
            SourceProjectId = ReadText(item, "source_project_id"),
            TargetProjectId = ReadText(item, "target_project_id"),
            ChangesCount = ReadText(item, "changes_count"),
            UserNotesCount = GetInt32(item, "user_notes_count"),
            Upvotes = GetInt32(item, "upvotes"),
            Downvotes = GetInt32(item, "downvotes"),
            PipelineStatus = GetString(pipeline, "status"),
            PipelineWebUrl = GetString(pipeline, "web_url"),
            PipelineSha = GetString(pipeline, "sha")
        }, config, item);
    }

    /// <summary>Fills the approval counts and returns the GitLab user ids of the approvers.</summary>
    public static IReadOnlyCollection<long> AddApprovals(GitLabMergeRequestDetailDto detail, JsonElement approvals)
    {
        if (approvals.TryGetProperty("approvals_left", out var left) && IsInt32(left, out var approvalsLeft))
            detail.ApprovalsLeft = approvalsLeft;

        if (!approvals.TryGetProperty("approved_by", out var approvedBy) || approvedBy.ValueKind != JsonValueKind.Array)
            return [];

        detail.ApprovalCount = approvedBy.GetArrayLength();
        return approvedBy.EnumerateArray()
            .Select(approval => ReadObject(approval, "user"))
            .OfType<JsonElement>()
            .Select(user => ReadInt64(user, "id"))
            .ToHashSet();
    }

    public static List<TaskGitCommitDto> MapCommits(JsonElement commits)
        // GitLab lists the oldest commit first.
        => commits.ValueKind == JsonValueKind.Array
            ? commits.EnumerateArray().Select(GitLabCommitMapper.MapMergeRequestCommit).Reverse().ToList()
            : [];

    public static List<GitLabMergeRequestChangeDto> MapChanges(JsonElement reply)
        => reply.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array
            ? changes.EnumerateArray().Select(MapChange).ToList()
            : [];

    public static GitLabDiscussionDto MapDiscussion(JsonElement item)
    {
        var discussion = new GitLabDiscussionDto
        {
            Id = ReadString(item, "id") ?? "",
            IndividualNote = ReadBoolean(item, "individual_note") ?? false
        };

        if (item.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Array)
            discussion.Notes = notes.EnumerateArray().Select(MapNote).ToList();

        return discussion;
    }

    public static GitLabDiscussionNoteDto MapNote(JsonElement item)
    {
        var author = ReadObject(item, "author");
        var position = ReadObject(item, "position");
        return new GitLabDiscussionNoteDto
        {
            Id = ReadInt64(item, "id"),
            Body = ReadString(item, "body") ?? "",
            Type = ReadString(item, "type"),
            Resolvable = ReadBoolean(item, "resolvable") ?? false,
            Resolved = ReadBoolean(item, "resolved") ?? false,
            System = ReadBoolean(item, "system") ?? false,
            CreatedAt = ReadDateTime(item, "created_at"),
            UpdatedAt = ReadDateTime(item, "updated_at"),
            AuthorName = ReadString(author, "name"),
            AuthorUsername = ReadString(author, "username"),
            AuthorAvatarUrl = ReadString(author, "avatar_url"),
            FilePath = ReadString(position, "new_path") ?? ReadString(position, "old_path"),
            OldLine = ReadInt32(position, "old_line"),
            NewLine = ReadInt32(position, "new_line")
        };
    }

    private static T FillListFields<T>(T target, ProductGitIntegrationRecord config, JsonElement item) where T : GitLabMergeRequestListItemDto
    {
        var author = ReadObject(item, "author");

        target.ConfigId = config.Id;
        target.ProjectId = config.ProjectId;
        target.ProjectName = string.IsNullOrWhiteSpace(config.ProjectName) ? config.ProjectId : config.ProjectName;
        target.BaseUrl = config.BaseUrl;
        target.Id = item.TryGetProperty("id", out var id) ? id.GetInt32() : 0;
        target.Iid = item.TryGetProperty("iid", out var iid) ? iid.GetInt32() : 0;
        target.Title = GetString(item, "title") ?? "";
        target.Description = GetString(item, "description");
        target.State = GetString(item, "state") ?? "";
        target.SourceBranch = GetString(item, "source_branch");
        target.TargetBranch = GetString(item, "target_branch");
        target.AuthorName = GetString(author, "name");
        target.AuthorUsername = GetString(author, "username");
        target.AuthorAvatarUrl = GetString(author, "avatar_url");
        target.WebUrl = GetString(item, "web_url");
        target.MergeStatus = GetString(item, "merge_status");
        // Older GitLab versions report a draft as "work in progress".
        target.Draft = ReadBoolean(item, "draft") ?? ReadBoolean(item, "work_in_progress") ?? false;
        target.CreatedAt = GetDateTime(item, "created_at");
        target.UpdatedAt = GetDateTime(item, "updated_at");
        return target;
    }

    private static GitLabMergeRequestChangeDto MapChange(JsonElement item)
    {
        var change = new GitLabMergeRequestChangeDto
        {
            OldPath = GetString(item, "old_path") ?? "",
            NewPath = GetString(item, "new_path") ?? "",
            Diff = GetString(item, "diff") ?? "",
            IsNew = GetBoolean(item, "new_file"),
            IsDeleted = GetBoolean(item, "deleted_file"),
            IsRenamed = GetBoolean(item, "renamed_file")
        };
        change.DisplayPath = string.IsNullOrWhiteSpace(change.NewPath) ? change.OldPath : change.NewPath;
        change.Status = ChangeStatus(change);
        return change;
    }

    private static string ChangeStatus(GitLabMergeRequestChangeDto change)
    {
        if (change.IsNew)
            return "added";
        if (change.IsDeleted)
            return "deleted";
        return change.IsRenamed ? "renamed" : "modified";
    }

    private static bool IsInt32(JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }
}
