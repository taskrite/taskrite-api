using System.Text.Json;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed partial class GitLabPermissionServiceTests
{
    [Theory]
    [InlineData("gitlab.mr.view")]
    [InlineData("gitlab.repository.view")]
    public async Task EffectiveConfigs_RepositoryOnlyReadIsDiscoverableWithoutMetadataGrant(string read)
    {
        var repo = new FakeGitLabPermissionRepository();
        repo.ProductMembers.Add((10, 42));
        repo.ProductConfigs[10] = new[] { 7, 8 };
        repo.RepositoryStates[(10, 42, 7)] = new Dictionary<string, string> { { read, "allow" }, { "gitlab.mr.review", "allow" }, { "gitlab.mr.merge", "deny" } };
        var service = new GitLabPermissionService(new FakeCurrentUserService(42), repo, new FakeAuditLogService());
        var result = await service.GetEffectiveConfigsAsync(10);
        Assert.True(result.Succeeded);
        var config = Assert.Single(result.Value!.Configs);
        Assert.Equal(7, config.ConfigId);
        Assert.True(config.Permissions.Single(p => p.Permission == read).Allowed);
        Assert.True(config.Permissions.Single(p => p.Permission == "gitlab.mr.review").Allowed);
        Assert.False(config.Permissions.Single(p => p.Permission == "gitlab.mr.merge").Allowed);
        var json = JsonSerializer.Serialize(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("baseUrl", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(42, result.Value.UserId);
        Assert.Equal(1, result.Value.ContractVersion);
    }

    [Fact]
    public async Task EffectiveConfigs_InheritAndDenyReuseTheSameResolver()
    {
        var repo = new FakeGitLabPermissionRepository();
        repo.ProductMembers.Add((10, 42));
        repo.ProductConfigs[10] = new[] { 7, 8 };
        repo.ProductStates[(10, 42)] = new Dictionary<string, string> { { "gitlab.mr.view", "allow" } };
        repo.RepositoryStates[(10, 42, 7)] = new Dictionary<string, string> { { "gitlab.mr.view", "deny" } };
        repo.RepositoryStates[(10, 42, 8)] = new Dictionary<string, string> { { "gitlab.mr.view", "inherit" } };
        var service = new GitLabPermissionService(new FakeCurrentUserService(42), repo, new FakeAuditLogService());
        var summary = await service.GetEffectiveConfigsAsync(10);
        Assert.Equal(8, Assert.Single(summary.Value!.Configs).ConfigId);
        Assert.False((await service.AuthorizeAsync(10, 7, "gitlab.mr.view")).Succeeded);
        Assert.True((await service.AuthorizeAsync(10, 8, "gitlab.mr.view")).Succeeded);
    }

    [Fact]
    public async Task EffectiveConfigs_RevokeAndCrossProductNeverReusePriorSummary()
    {
        var repo = new FakeGitLabPermissionRepository();
        repo.ProductMembers.Add((10, 42));
        repo.ProductConfigs[10] = new[] { 7 };
        repo.ProductConfigs[20] = new[] { 8 };
        repo.GitLabAdministrators.Add((10, 42));
        var service = new GitLabPermissionService(new FakeCurrentUserService(42), repo, new FakeAuditLogService());
        Assert.Single((await service.GetEffectiveConfigsAsync(10)).Value!.Configs);
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetEffectiveConfigsAsync(20)).ErrorType);
        repo.ProductMembers.Clear();
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetEffectiveConfigsAsync(10)).ErrorType);
    }

    [Fact]
    public async Task EffectiveConfigs_AnonymousNeverReturnsIds()
    {
        var service = new GitLabPermissionService(new FakeCurrentUserService(0), new FakeGitLabPermissionRepository(), new FakeAuditLogService());
        Assert.Equal(OperationErrorType.Unauthorized, (await service.GetEffectiveConfigsAsync(10)).ErrorType);
    }
}
