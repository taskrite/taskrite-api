using System.Text.RegularExpressions;

namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>A full or abbreviated commit id. Anything else must not reach a GitLab address.</summary>
public static partial class GitLabCommitId
{
    public static bool IsValid(string? value) => value is not null && CommitId().IsMatch(value);

    [GeneratedRegex(@"\A[0-9a-fA-F]{7,64}\z")]
    private static partial Regex CommitId();
}
