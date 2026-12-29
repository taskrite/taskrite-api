namespace TaskRite.Api.Application.GitLabIntegrations;

public class GitLabPipelineDto
{
    public int ConfigId { get; set; }
    public string ProjectId { get; set; } = "";
    public string? ProjectName { get; set; }
    public string BaseUrl { get; set; } = "";
    public long Id { get; set; }
    public long Iid { get; set; }
    public string Status { get; set; } = "";
    public string? Ref { get; set; }
    public string? Sha { get; set; }
    public string? Source { get; set; }
    public string? WebUrl { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public int? Duration { get; set; }
    public string? UserName { get; set; }
    public string? UserUsername { get; set; }
    public string? UserAvatarUrl { get; set; }
}

public class GitLabPipelineJobDto
{
    public int ConfigId { get; set; }
    public string ProjectId { get; set; } = "";
    public string? ProjectName { get; set; }
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Stage { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Ref { get; set; }
    public string? Tag { get; set; }
    public bool AllowFailure { get; set; }
    public bool Manual { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public int? Duration { get; set; }
    public string? WebUrl { get; set; }
    public string? RunnerDescription { get; set; }
    public string? CommitSha { get; set; }
    public string? UserName { get; set; }
    public string? UserUsername { get; set; }
}

public class GitLabPipelineDetailDto : GitLabPipelineDto
{
    public List<GitLabPipelineJobDto> Jobs { get; set; } = new();
}

public class GitLabJobTraceDto
{
    public int ConfigId { get; set; }
    public long JobId { get; set; }
    public string Trace { get; set; } = "";
    public bool Truncated { get; set; }

    /// <summary>
    /// The full size of the log in bytes. When the log is truncated and GitLab did not announce its size,
    /// this is the number of bytes in <see cref="Trace"/>, so the log is larger than this.
    /// </summary>
    public long Size { get; set; }
}
