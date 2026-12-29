namespace TaskRite.Api.Application.GitLabIntegrations;

public class GitLabMergeRequestListItemDto
{
    public int ConfigId { get; set; }
    public string ProjectId { get; set; } = "";
    public string? ProjectName { get; set; }
    public string BaseUrl { get; set; } = "";
    public int Id { get; set; }
    public int Iid { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string State { get; set; } = "";
    public string? SourceBranch { get; set; }
    public string? TargetBranch { get; set; }
    public string? AuthorName { get; set; }
    public string? AuthorUsername { get; set; }
    public string? AuthorAvatarUrl { get; set; }
    public string? WebUrl { get; set; }
    public string? MergeStatus { get; set; }
    public bool Draft { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class GitLabMergeRequestDetailDto : GitLabMergeRequestListItemDto
{
    public string? DetailedMergeStatus { get; set; }
    public bool? HasConflicts { get; set; }
    public bool? BlockingDiscussionsResolved { get; set; }
    public bool? ShouldRemoveSourceBranch { get; set; }
    public string? MergeWhenPipelineSucceeds { get; set; }
    public string? MergedAt { get; set; }
    public string? ClosedAt { get; set; }
    public string? SourceProjectId { get; set; }
    public string? TargetProjectId { get; set; }
    public string? ChangesCount { get; set; }
    public int? UserNotesCount { get; set; }
    public int? Upvotes { get; set; }
    public int? Downvotes { get; set; }
    public string? PipelineStatus { get; set; }
    public string? PipelineWebUrl { get; set; }
    public string? PipelineSha { get; set; }
    public int? ApprovalsLeft { get; set; }

    /// <summary>Whether the owner of the connection's token approved; every TaskRite user approves with that token. False when unknown.</summary>
    public bool ApprovedByCurrentUser { get; set; }
    public int ApprovalCount { get; set; }
    public List<TaskGitCommitDto> Commits { get; set; } = new();
    public List<GitLabMergeRequestChangeDto> Changes { get; set; } = new();
}

public class GitLabMergeRequestChangeDto
{
    public string OldPath { get; set; } = "";
    public string NewPath { get; set; } = "";
    public string DisplayPath { get; set; } = "";
    public string Status { get; set; } = "modified";
    public string Diff { get; set; } = "";
    public bool IsNew { get; set; }
    public bool IsDeleted { get; set; }
    public bool IsRenamed { get; set; }
}

public class CreateGitLabMergeRequestRequest
{
    public int ConfigId { get; set; }
    public string SourceBranch { get; set; } = "";
    public string TargetBranch { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public bool RemoveSourceBranch { get; set; }
}

public class CreateGitLabDiscussionRequest
{
    public string Body { get; set; } = "";
}

public class GitLabDiscussionDto
{
    public string Id { get; set; } = "";
    public bool IndividualNote { get; set; }
    public List<GitLabDiscussionNoteDto> Notes { get; set; } = new();
}

public class GitLabDiscussionNoteDto
{
    public long Id { get; set; }
    public string Body { get; set; } = "";
    public string? Type { get; set; }
    public bool Resolvable { get; set; }
    public bool Resolved { get; set; }
    public bool System { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? AuthorName { get; set; }
    public string? AuthorUsername { get; set; }
    public string? AuthorAvatarUrl { get; set; }
    public string? FilePath { get; set; }
    public int? OldLine { get; set; }
    public int? NewLine { get; set; }
}

public sealed class ResolveGitLabDiscussionRequest
{
    public bool Resolved { get; set; } = true;
}
