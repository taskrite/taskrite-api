using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.GitLabIntegrations;

public class GitLabBranchDto
{
    public string Name { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool IsProtected { get; set; }
    public string? CommitSha { get; set; }
}

public class TaskGitCommitDto
{
    public string Sha { get; set; } = "";
    public string ShortSha { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Message { get; set; }
    public string AuthorName { get; set; } = "";
    public string CommittedDate { get; set; } = "";
    public string? WebUrl { get; set; }
    public int? Additions { get; set; }
    public int? Deletions { get; set; }
    public int? TotalChanges { get; set; }
    public string? PipelineStatus { get; set; }
}

public class GitLabBranchCreateResult
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RemoteOutcome { get; set; }
    public bool Success { get; set; }
    public bool RemoteBranchCreated { get; set; }
    public string? BranchName { get; set; }
    public string? StartSha { get; set; }
}
