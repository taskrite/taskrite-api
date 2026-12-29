using System.Text.Json;
using TaskRite.Api.Application.GitLabIntegrations;
using static TaskRite.Api.Infrastructure.GitLabIntegrations.GitLabJson;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

internal static class GitLabCommitMapper
{
    private const int ShortShaLength = 8;

    /// <summary>A commit of a branch listing.</summary>
    public static TaskGitCommitDto MapBranchCommit(JsonElement item)
    {
        var commit = MapCommit(item, dateProperty: "committed_date");
        commit.WebUrl = GetString(item, "web_url");
        return commit;
    }

    /// <summary>A commit of a branch comparison: dated by its creation and shown without a link.</summary>
    public static TaskGitCommitDto MapComparedCommit(JsonElement item) => MapCommit(item, dateProperty: "created_at");

    /// <summary>A commit of a merge request: a missing title or short id is filled in from the full id.</summary>
    public static TaskGitCommitDto MapMergeRequestCommit(JsonElement item)
    {
        var commit = MapCommit(item, dateProperty: "created_at");
        commit.WebUrl = GetString(item, "web_url");
        commit.Title = GetString(item, "title") ?? commit.Sha;
        if (string.IsNullOrWhiteSpace(commit.ShortSha))
            commit.ShortSha = commit.Sha[..Math.Min(ShortShaLength, commit.Sha.Length)];
        return commit;
    }

    private static TaskGitCommitDto MapCommit(JsonElement item, string dateProperty) => new()
    {
        Sha = GetString(item, "id") ?? "",
        ShortSha = GetString(item, "short_id") ?? "",
        Title = GetString(item, "title") ?? "",
        Message = GetString(item, "message"),
        AuthorName = GetString(item, "author_name") ?? "",
        CommittedDate = GetString(item, dateProperty) ?? ""
    };
}
