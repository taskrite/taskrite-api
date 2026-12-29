using System.Text.Json;
using TaskRite.Api.Application.GitLabIntegrations;
using static TaskRite.Api.Infrastructure.GitLabIntegrations.GitLabJson;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

internal static class GitLabPipelineMapper
{
    public static GitLabPipelineDto MapPipeline(ProductGitIntegrationRecord config, JsonElement item)
        => FillPipelineFields(new GitLabPipelineDto(), config, item);

    public static GitLabPipelineDetailDto MapPipelineDetail(ProductGitIntegrationRecord config, JsonElement item)
        => FillPipelineFields(new GitLabPipelineDetailDto(), config, item);

    public static GitLabPipelineJobDto MapJob(ProductGitIntegrationRecord config, JsonElement item)
    {
        var user = ReadObject(item, "user");
        var status = ReadString(item, "status") ?? "";
        return new GitLabPipelineJobDto
        {
            ConfigId = config.Id,
            ProjectId = config.ProjectId,
            ProjectName = ProjectName(config),
            Id = ReadInt64(item, "id"),
            Name = ReadString(item, "name") ?? "",
            Stage = ReadString(item, "stage") ?? "",
            Status = status,
            Ref = ReadString(item, "ref"),
            Tag = ReadString(item, "tag"),
            AllowFailure = ReadBoolean(item, "allow_failure") ?? false,
            Manual = IsManual(ReadString(item, "when")) || IsManual(status),
            CreatedAt = ReadDateTime(item, "created_at"),
            StartedAt = ReadDateTime(item, "started_at"),
            FinishedAt = ReadDateTime(item, "finished_at"),
            Duration = ReadInt32(item, "duration"),
            WebUrl = ReadString(item, "web_url"),
            RunnerDescription = ReadString(ReadObject(item, "runner"), "description"),
            CommitSha = ReadString(ReadObject(item, "commit"), "id"),
            UserName = ReadString(user, "name"),
            UserUsername = ReadString(user, "username")
        };
    }

    private static T FillPipelineFields<T>(T target, ProductGitIntegrationRecord config, JsonElement item) where T : GitLabPipelineDto
    {
        var user = ReadObject(item, "user");

        target.ConfigId = config.Id;
        target.ProjectId = config.ProjectId;
        target.ProjectName = ProjectName(config);
        target.BaseUrl = config.BaseUrl;
        target.Id = ReadInt64(item, "id");
        target.Iid = ReadInt64(item, "iid");
        target.Status = ReadString(item, "status") ?? "";
        target.Ref = ReadString(item, "ref");
        target.Sha = ReadString(item, "sha");
        target.Source = ReadString(item, "source");
        target.WebUrl = ReadString(item, "web_url");
        target.CreatedAt = ReadDateTime(item, "created_at");
        target.UpdatedAt = ReadDateTime(item, "updated_at");
        target.StartedAt = ReadDateTime(item, "started_at");
        target.FinishedAt = ReadDateTime(item, "finished_at");
        target.Duration = ReadInt32(item, "duration");
        target.UserName = ReadString(user, "name");
        target.UserUsername = ReadString(user, "username");
        target.UserAvatarUrl = ReadString(user, "avatar_url");
        return target;
    }

    private static string? ProjectName(ProductGitIntegrationRecord config)
        => string.IsNullOrWhiteSpace(config.ProjectName) ? config.ProjectId : config.ProjectName;

    private static bool IsManual(string? value) => string.Equals(value, "manual", StringComparison.OrdinalIgnoreCase);
}
