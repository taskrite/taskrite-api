using System.Text.Json;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public class GitLabPipelineMappingTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("false")]
    [InlineData("\"not-a-date\"")]
    public void Pending_job_null_or_invalid_dates_do_not_crash_mapping(string date)
    {
        using var json = JsonDocument.Parse(
            "{\"id\":9000000001,\"name\":\"pending-build\",\"stage\":\"test\",\"status\":\"pending\",\"started_at\":"
                + date
                + ",\"finished_at\":null,\"created_at\":\"2026-11-01T10:00:00Z\",\"runner\":null}");
        var config = new ProductGitIntegrationRecord { Id = 3, ProjectId = "synthetic/project" };
        var mapped = GitLabPipelineMapper.MapJob(config, json.RootElement);
        Assert.Equal(9000000001L, mapped.Id);
        Assert.Null(mapped.StartedAt);
        Assert.Null(mapped.FinishedAt);
        Assert.NotNull(mapped.CreatedAt);
        Assert.Equal(3, mapped.ConfigId);
    }
}
