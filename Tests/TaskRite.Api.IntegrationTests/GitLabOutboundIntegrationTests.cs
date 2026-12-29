using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "GitLab")]
public sealed class GitLabOutboundIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _sql;
    public GitLabOutboundIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    [Theory]
    [InlineData("branches")]
    [InlineData("commits")]
    [InlineData("commits-since")]
    [InlineData("commit-diff")]
    [InlineData("create-branch")]
    [InlineData("merge-requests")]
    [InlineData("merge-request-detail")]
    [InlineData("create-merge-request")]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("merge")]
    [InlineData("pipelines")]
    [InlineData("pipeline-detail")]
    [InlineData("jobs")]
    [InlineData("job-trace")]
    [InlineData("retry-job")]
    [InlineData("play-job")]
    [InlineData("cancel-pipeline")]
    [InlineData("discussions")]
    [InlineData("create-discussion")]
    [InlineData("reply")]
    [InlineData("resolve")]
    public async Task Stored_legacy_config_cannot_bypass_shared_egress_in_any_outbound_workflow(string operation)
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var connection = await _sql.OpenConnectionAsync();
        var configuration = Config();
        var dns = new FixedDns(IPAddress.Parse("10.20.30.40"));
        var policy = new GitLabEgressPolicy(configuration, dns);
        var protector = new GitLabTokenProtector(configuration);

        var id = await connection.ExecuteScalarAsync<int>("""
            INSERT dbo.Product_Git_Integrations(ProductId,Provider,BaseUrl,ProjectName,ProjectId,PersonalAccessToken,DefaultBranch,
                IsActive,CreatedAt,UpdatedAt)
            VALUES(@Product,'gitlab','https://legacy-private.fixture.test','fixture','1',NULL,'main',1,GETDATE(),GETDATE());
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { Product = data.ProductAId });
        var encrypted = protector.Protect("synthetic-fixture-gitlab-token", data.ProductAId, id, "https://legacy-private.fixture.test");
        await connection.ExecuteAsync("""
            UPDATE dbo.Product_Git_Integrations
            SET PersonalAccessToken=@encrypted,TokenProtectionVersion=3
            WHERE Id=@id
            """, new { encrypted, id });
        try
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddSingleton<IOutboundDnsResolver>(dns);
            services.AddSingleton<IGitLabEgressPolicy>(policy);
            services.AddTaskRiteGitLabHttpClient();
            await using var provider = services.BuildServiceProvider();
            var factory = new CountingFactory(provider.GetRequiredService<IHttpClientFactory>());
            var connections = new GitLabConnectionStore(configuration, protector, policy);
            var projects = new GitLabProjectConnector(factory, connections);
            var branches = new GitLabBranchClient(projects, new TaskRiteMetrics());
            var mergeRequests = new GitLabMergeRequestClient(
                projects,
                connections,
                new GitLabTokenOwner(new MemoryCache(new MemoryCacheOptions())));
            var pipelines = new GitLabPipelineClient(projects);
            Func<Task> invoke = operation switch
            {
                "branches" => async () => { await branches.GetBranchesAsync(data.ProductAId, id); }
                ,
                "commits" => async () => { await branches.GetBranchCommitsAsync(data.ProductAId, "main", id); }
                ,
                "commits-since" => async () => { await branches.GetBranchCommitsSinceAsync(data.ProductAId, "main", "abc", id); }
                ,
                "commit-diff" => async () => { await branches.GetCommitDiffAsync(data.ProductAId, "main", new string('a', 40), id); }
                ,
                "create-branch" => async () => { await branches.CreateBranchIfConfiguredAsync(data.ProductAId, "fixture", id, "main"); }
                ,
                "merge-requests" => async () => { await mergeRequests.GetMergeRequestsAsync(data.ProductAId, id, "opened"); }
                ,
                "merge-request-detail" => async () => { await mergeRequests.GetMergeRequestDetailAsync(data.ProductAId, id, 1); }
                ,
                "create-merge-request" => async () =>
                {
                    await mergeRequests.CreateMergeRequestAsync(
                        data.ProductAId,
                        new() { ConfigId = id, SourceBranch = "fixture", TargetBranch = "main", Title = "Fixture" });
                }
                ,
                "approve" => async () => { await mergeRequests.ApproveMergeRequestAsync(data.ProductAId, id, 1); }
                ,
                "reject" => async () => { await mergeRequests.RejectMergeRequestAsync(data.ProductAId, id, 1); }
                ,
                "merge" => async () => { await mergeRequests.MergeMergeRequestAsync(data.ProductAId, id, 1); }
                ,
                "pipelines" => async () => { await pipelines.GetPipelinesAsync(data.ProductAId, id); }
                ,
                "pipeline-detail" => async () => { await pipelines.GetPipelineDetailAsync(data.ProductAId, id, 1); }
                ,
                "jobs" => async () => { await pipelines.GetPipelineJobsAsync(data.ProductAId, id, 1); }
                ,
                "job-trace" => async () => { await pipelines.GetJobTraceAsync(data.ProductAId, id, 1); }
                ,
                "retry-job" => async () => { await pipelines.RetryJobAsync(data.ProductAId, id, 1); }
                ,
                "play-job" => async () => { await pipelines.PlayJobAsync(data.ProductAId, id, 1); }
                ,
                "cancel-pipeline" => async () => { await pipelines.CancelPipelineAsync(data.ProductAId, id, 1); }
                ,
                "discussions" => async () => { await mergeRequests.GetMergeRequestDiscussionsAsync(data.ProductAId, id, 1); }
                ,
                "create-discussion" => async () =>
                {
                    await mergeRequests.CreateMergeRequestDiscussionAsync(data.ProductAId, id, 1, new() { Body = "Fixture" });
                }
                ,
                "reply" => async () =>
                {
                    await mergeRequests.ReplyToDiscussionAsync(data.ProductAId, id, 1, "fixture", new() { Body = "Fixture" });
                }
                ,
                "resolve" => async () =>
                {
                    await mergeRequests.ResolveDiscussionAsync(data.ProductAId, id, 1, "fixture", 1, true);
                }
                ,
                _ => throw new InvalidOperationException()
            };
            var error = await Assert.ThrowsAnyAsync<HttpRequestException>(invoke);
            Assert.True(factory.Count > 0);
            Assert.All(factory.Names, name => Assert.Equal("GitLab", name));
            Assert.DoesNotContain("synthetic-fixture-gitlab-token", error.ToString());
        }
        finally
        {
            await connection.ExecuteAsync("DELETE dbo.Product_Git_Integrations WHERE Id=@id", new { id });
        }
    }

    [Fact]
    public async Task Config_validation_is_enforced_before_write_and_host_change_requires_a_new_token()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var connection = await _sql.OpenConnectionAsync();
        var configuration = Config();
        var policy = new GitLabEgressPolicy(configuration, new FixedDns(IPAddress.Parse("93.184.216.34")));
        var protector = new GitLabTokenProtector(configuration);
        var service = new GitLabConnectionStore(configuration, protector, policy);
        try
        {
            await Assert.ThrowsAsync<OutboundEgressPolicyException>(() => service.SaveProductConfigsAsync(
                data.ProductAId,
                new() { new() { BaseUrl = "https://localhost", ProjectId = "1", PersonalAccessToken = "synthetic-token" } }));
            Assert.Equal(
                0,
                await connection.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Product_Git_Integrations WHERE ProductId=@Product",
                    new { Product = data.ProductAId }));
            await service.SaveProductConfigsAsync(
                data.ProductAId,
                new()
                {
                    new()
                    {
                        BaseUrl = "https://gitlab.fixture.test",
                        ProjectName = "fixture",
                        ProjectId = "1",
                        PersonalAccessToken = "synthetic-first-token"
                    }
                });
            var saved = (await service.GetProductConfigsAsync(data.ProductAId)).Single();
            Assert.True(saved.HasToken);
            Assert.DoesNotContain("synthetic-first-token", JsonSerializer.Serialize(saved));
            var ciphertext = await connection.ExecuteScalarAsync<string>(
                "SELECT PersonalAccessToken FROM dbo.Product_Git_Integrations WHERE Id=@Id",
                new { saved.Id });
            Assert.NotEqual("synthetic-first-token", ciphertext);
            Assert.Equal("synthetic-first-token", protector.Unprotect(ciphertext!, data.ProductAId, saved.Id, saved.BaseUrl, 3));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveProductConfigsAsync(
                data.ProductAId,
                new() { new() { Id = saved.Id, BaseUrl = "https://attacker.fixture.test", ProjectId = "1", IsActive = true } }));
            Assert.Equal(
                "https://gitlab.fixture.test",
                await connection.ExecuteScalarAsync<string>(
                    "SELECT BaseUrl FROM dbo.Product_Git_Integrations WHERE Id=@Id",
                    new { saved.Id }));
            Assert.Equal(
                ciphertext,
                await connection.ExecuteScalarAsync<string>(
                    "SELECT PersonalAccessToken FROM dbo.Product_Git_Integrations WHERE Id=@Id",
                    new { saved.Id }));
            await service.SaveProductConfigsAsync(
                data.ProductAId,
                new()
                {
                    new()
                    {
                        Id = saved.Id,
                        BaseUrl = "https://alternate.fixture.test",
                        ProjectId = "1",
                        PersonalAccessToken = "synthetic-second-token",
                        IsActive = true
                    }
                });
            var changed = await connection.ExecuteScalarAsync<string>(
                "SELECT PersonalAccessToken FROM dbo.Product_Git_Integrations WHERE Id=@Id",
                new { saved.Id });
            Assert.Equal(
                "synthetic-second-token",
                protector.Unprotect(changed!, data.ProductAId, saved.Id, "https://alternate.fixture.test", 3));
            Assert.NotEqual("synthetic-second-token", changed);
        }
        finally
        {
            await connection.ExecuteAsync(
                "DELETE dbo.Product_Git_Integrations WHERE ProductId=@Product",
                new { Product = data.ProductAId });
        }
    }

    [Fact]
    public async Task Saving_one_connection_keeps_the_connections_that_are_not_in_the_request()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(_sql);
        await using var connection = await _sql.OpenConnectionAsync();
        var configuration = Config();
        var store = new GitLabConnectionStore(
            configuration,
            new GitLabTokenProtector(configuration),
            new GitLabEgressPolicy(configuration, new FixedDns(IPAddress.Parse("93.184.216.34"))));
        ProductGitIntegrationItemRequest Item(string projectId)
            => new()
            {
                BaseUrl = "https://gitlab.fixture.test",
                ProjectName = "fixture",
                ProjectId = projectId,
                PersonalAccessToken = "synthetic-token"
            };
        try
        {
            await store.SaveProductConfigsAsync(data.ProductAId, [Item("1"), Item("2")]);
            var first = (await store.GetProductConfigsAsync(data.ProductAId)).Single(config => config.ProjectId == "1");
            var renamed = Item("1");
            renamed.Id = first.Id;
            renamed.ProjectName = "renamed";

            await store.SaveProductConfigsAsync(data.ProductAId, [renamed]);
            await store.SaveProductConfigsAsync(data.ProductAId, [Item("3")]);

            var stored = await store.GetProductConfigsAsync(data.ProductAId);
            Assert.Equal(["1", "2", "3"], stored.Select(config => config.ProjectId).Order());
            Assert.Equal("renamed", stored.Single(config => config.Id == first.Id).ProjectName);
        }
        finally
        {
            await connection.ExecuteAsync(
                "DELETE dbo.Product_Git_Integrations WHERE ProductId=@Product",
                new { Product = data.ProductAId });
        }
    }

    private IConfiguration Config()
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _sql.ConnectionString,
                ["Deployment:Mode"] = "SaaS",
                ["GitLab:TokenProtection:EncryptionKeyId"] = "taskrite-tests",
                ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            })
            .Build();

    private sealed class FixedDns(IPAddress address) : IOutboundDnsResolver
    {
        public Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken = default)
            => Task.FromResult(new[] { address });
    }

    private sealed class CountingFactory(IHttpClientFactory factory) : IHttpClientFactory
    {
        public int Count { get; private set; }
        public List<string> Names { get; } = new();

        public HttpClient CreateClient(string name)
        {
            Count++;
            Names.Add(name);
            return factory.CreateClient(name);
        }
    }

    private sealed class NeverHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Config writes must not perform HTTP requests.");
    }
}
