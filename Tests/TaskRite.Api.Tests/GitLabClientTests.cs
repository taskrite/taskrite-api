using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>The requests that GitLab receives and how its replies are read, without a database or a network.</summary>
public sealed class GitLabClientTests
{
    private const string ProjectUrl = "https://gitlab.fixture.test/api/v4/projects/group%2Fproject";
    private static readonly string Sha = new('a', 40);
    private static readonly string BranchReply = """{"name":"one","commit":{"id":"SHA"}}""".Replace("SHA", Sha);

    private readonly GitLabStub _gitLab = new();
    private readonly GitLabTokenOwner _tokenOwner = new(new MemoryCache(new MemoryCacheOptions()));

    private readonly ProductGitIntegrationRecord _config = new()
    {
        Id = 3,
        ProductId = 9,
        BaseUrl = "https://gitlab.fixture.test/",
        ProjectId = "group/project",
        PersonalAccessToken = "synthetic-token",
        IsActive = true
    };

    [Fact]
    public async Task Branch_commits_are_requested_with_both_token_headers()
    {
        _gitLab.Reply("""[{"id":"abc","short_id":"a","title":"t","committed_date":"2026-11-01","created_at":"2026-10-01","web_url":"https://x"}]""");

        var commit = Assert.Single(await Branches().GetBranchCommitsAsync(9, "feature/one", 3));

        Assert.Equal($"GET {ProjectUrl}/repository/commits?ref_name=feature%2Fone&per_page=20 bearer private", Assert.Single(_gitLab.Requests));
        Assert.Equal(("2026-11-01", "https://x"), (commit.CommittedDate, commit.WebUrl));
    }

    [Fact]
    public async Task Compared_commits_are_newest_first_and_requested_with_the_private_token_only()
    {
        _gitLab.Reply("""{"commits":[{"id":"old","created_at":"2026-10-01","web_url":"https://x"},{"id":"new","created_at":"2026-10-02"}]}""");

        var commits = await Branches().GetBranchCommitsSinceAsync(9, "one", "start", 3);

        Assert.Equal($"GET {ProjectUrl}/repository/compare?from=start&to=one&straight=true private", Assert.Single(_gitLab.Requests));
        Assert.Equal(["new", "old"], commits.Select(commit => commit.Sha));
        Assert.All(commits, commit => Assert.Null(commit.WebUrl));
    }

    [Fact]
    public async Task New_branch_is_verified_by_name_and_full_sha()
    {
        _gitLab.Reply("", HttpStatusCode.NotFound);
        _gitLab.Reply(BranchReply, HttpStatusCode.Created);

        var result = await Branches().CreateBranchWithPinnedConfigAsync(_config, "one");

        Assert.Equal(
            [$"GET {ProjectUrl}/repository/branches/one private", $"POST {ProjectUrl}/repository/branches private branch=one&ref=main"],
            _gitLab.Requests);
        Assert.True(result!.Success && result.RemoteBranchCreated);
        Assert.Equal("CreatedIdentityVerified", result.RemoteOutcome);
        Assert.Equal(Sha, result.StartSha);
    }

    [Fact]
    public async Task Broken_connection_during_create_is_resolved_by_looking_the_branch_up()
    {
        _gitLab.Reply("", HttpStatusCode.NotFound);
        _gitLab.Fail(new HttpRequestException("synthetic"));
        _gitLab.Reply(BranchReply);

        var result = await Branches().CreateBranchWithPinnedConfigAsync(_config, "one");

        Assert.Equal(3, _gitLab.Requests.Count);
        Assert.True(result!.Success);
        Assert.False(result.RemoteBranchCreated);
        Assert.Equal(Sha, result.StartSha);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, "Rejected")]
    [InlineData(HttpStatusCode.BadGateway, "Unknown")]
    public async Task Refused_create_tells_a_certain_refusal_from_an_unknown_outcome(HttpStatusCode status, string outcome)
    {
        _gitLab.Reply("", HttpStatusCode.NotFound);
        _gitLab.Reply("", status);

        var result = await Branches().CreateBranchWithPinnedConfigAsync(_config, "one");

        Assert.False(result!.Success);
        Assert.Equal(outcome, result.RemoteOutcome);
    }

    [Fact]
    public async Task Switched_off_connection_is_used_for_the_merge_request_list_only()
    {
        _config.IsActive = false;
        _gitLab.Reply("[]");

        await MergeRequests().GetMergeRequestsAsync(9, 3, "unknown-state");
        Assert.Null(await MergeRequests().GetMergeRequestDetailAsync(9, 3, 7));

        Assert.Equal($"GET {ProjectUrl}/merge_requests?state=opened&order_by=updated_at&sort=desc&per_page=100 bearer private", Assert.Single(_gitLab.Requests));
    }

    [Fact]
    public async Task Merge_request_detail_combines_its_replies()
    {
        _gitLab.Reply("""{"id":70,"iid":7,"title":"MR","state":"opened","author":{"name":"Ada"},"work_in_progress":true,"user_notes_count":2,"pipeline":{"status":"success"}}""");
        _gitLab.Reply("""{"approvals_left":1,"approved_by":[{"user":{"id":5}},{"user":{"id":6}}]}""");
        _gitLab.Reply("""{"id":6}""");
        _gitLab.Reply("""[{"id":"0123456789"},{"id":"second","short_id":"s","title":"T"}]""");
        _gitLab.Reply("""{"changes":[{"old_path":"a","new_path":"b","diff":"d","renamed_file":true},{"old_path":"gone","new_path":"","deleted_file":true}]}""");

        var detail = (await MergeRequests().GetMergeRequestDetailAsync(9, 3, 7))!;

        Assert.Equal((3, 7, "group/project", "Ada", true, 2, "success"),
            (detail.ConfigId, detail.Iid, detail.ProjectName, detail.AuthorName, detail.Draft, detail.UserNotesCount, detail.PipelineStatus));
        Assert.Equal((1, 2, true), (detail.ApprovalsLeft, detail.ApprovalCount, detail.ApprovedByCurrentUser));
        Assert.Equal([("s", "T"), ("01234567", "0123456789")], detail.Commits.Select(commit => (commit.ShortSha, commit.Title)));
        Assert.Equal([("b", "renamed"), ("gone", "deleted")], detail.Changes.Select(change => (change.DisplayPath, change.Status)));
    }

    [Fact]
    public async Task Approval_belongs_to_the_owner_of_the_token_who_is_looked_up_once()
    {
        ReplyWithApprovalOf(6);
        _gitLab.Reply("""{"id":6}""");
        ReplyWithNothingElse();
        ReplyWithApprovalOf(5);
        ReplyWithNothingElse();

        var approvedByOwner = (await MergeRequests().GetMergeRequestDetailAsync(9, 3, 7))!;
        var approvedByAnother = (await MergeRequests().GetMergeRequestDetailAsync(9, 3, 7))!;

        Assert.True(approvedByOwner.ApprovedByCurrentUser);
        Assert.False(approvedByAnother.ApprovedByCurrentUser);
        Assert.Single(_gitLab.Requests, "GET https://gitlab.fixture.test/api/v4/user bearer private");
    }

    [Fact]
    public async Task New_token_can_belong_to_another_user()
    {
        ReplyWithApprovalOf(6);
        _gitLab.Reply("""{"id":6}""");
        ReplyWithNothingElse();
        await MergeRequests().GetMergeRequestDetailAsync(9, 3, 7);

        _config.PersonalAccessToken = "replaced-token";
        ReplyWithApprovalOf(6);
        _gitLab.Reply("""{"id":8}""");
        ReplyWithNothingElse();

        Assert.False((await MergeRequests().GetMergeRequestDetailAsync(9, 3, 7))!.ApprovedByCurrentUser);
    }

    [Fact]
    public async Task Unknown_token_owner_is_not_reported_as_approver_and_is_asked_for_again()
    {
        for (var visit = 0; visit < 2; visit++)
        {
            ReplyWithApprovalOf(6);
            _gitLab.Reply("", HttpStatusCode.Forbidden);
            ReplyWithNothingElse();

            var detail = (await MergeRequests().GetMergeRequestDetailAsync(9, 3, 7))!;

            Assert.Equal((1, false), (detail.ApprovalCount, detail.ApprovedByCurrentUser));
        }

        Assert.Equal(2, _gitLab.Requests.Count(request => request.Contains("/api/v4/user")));
    }

    [Fact]
    public async Task Merge_leaves_the_source_branch_to_the_choice_stored_in_GitLab()
    {
        _gitLab.Reply("{}");

        Assert.True(await MergeRequests().MergeMergeRequestAsync(9, 3, 7));

        Assert.Equal($"PUT {ProjectUrl}/merge_requests/7/merge bearer private", Assert.Single(_gitLab.Requests).TrimEnd());
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task Choice_about_the_source_branch_is_stored_when_the_merge_request_is_created(bool remove, string sent)
    {
        _gitLab.Reply("{}");

        await MergeRequests().CreateMergeRequestAsync(9, new() { ConfigId = 3, SourceBranch = "one", TargetBranch = "main", Title = "MR", RemoveSourceBranch = remove });

        Assert.EndsWith($"&remove_source_branch={sent}", Assert.Single(_gitLab.Requests));
    }

    [Fact]
    public async Task Pipeline_filters_and_page_limits_are_part_of_the_request()
    {
        _gitLab.Reply("""[{"id":1,"status":"failed","user":null},{"id":2,"status":"success","duration":4}]""");

        var pipelines = await Pipelines().GetPipelinesAsync(9, 3, " failed ", "feature/one", page: 0, pageSize: 500);

        Assert.Equal(
            $"GET {ProjectUrl}/pipelines?page=1&per_page=100&order_by=updated_at&sort=desc&status=failed&ref=feature%2Fone bearer private",
            Assert.Single(_gitLab.Requests));
        Assert.Equal([2L, 1L], pipelines.Select(pipeline => pipeline.Id));
    }

    [Fact]
    public async Task Job_trace_is_cut_at_the_limit_and_reports_its_full_size()
    {
        _gitLab.Reply(new string('x', 1500));

        var trace = (await Pipelines().GetJobTraceAsync(9, 3, 5, maxBytes: 1))!;

        Assert.Equal((1000, 1500L, true), (trace.Trace.Length, trace.Size, trace.Truncated));
    }

    [Theory]
    [InlineData(1000, 1000, false)]
    [InlineData(1001, 1000, true)]
    public async Task Job_trace_without_an_announced_size_reports_the_bytes_it_shows(int sent, int shown, bool truncated)
    {
        _gitLab.Reply(new EndlessLog(sent));

        var trace = (await Pipelines().GetJobTraceAsync(9, 3, 5, maxBytes: 1000))!;

        Assert.Equal((shown, (long)shown, truncated), (trace.Trace.Length, trace.Size, trace.Truncated));
    }

    [Fact]
    public async Task Job_trace_is_read_up_to_the_limit_only()
    {
        var log = new EndlessLog(int.MaxValue);
        _gitLab.Reply(log);

        await Pipelines().GetJobTraceAsync(9, 3, 5, maxBytes: 1000);

        Assert.InRange(log.Position, 1001, 100_000);
    }

    [Fact]
    public async Task Reply_that_is_too_large_is_refused()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGitLabEgressPolicy>(new AllowAll());
        services.AddSingleton<IOutboundDnsResolver, SystemOutboundDnsResolver>();
        services.AddTaskRiteGitLabHttpClient();
        services.AddHttpClient("GitLab").ConfigurePrimaryHttpMessageHandler(() => _gitLab);
        await using var provider = services.BuildServiceProvider();
        var projects = new GitLabProjectConnector(provider.GetRequiredService<IHttpClientFactory>(), new SingleConnection(_config));
        _gitLab.Reply(new EndlessLog(int.MaxValue));

        await Assert.ThrowsAsync<HttpRequestException>(() => new GitLabPipelineClient(projects).GetPipelinesAsync(9, 3));
    }

    private void ReplyWithApprovalOf(int gitLabUserId)
    {
        _gitLab.Reply("""{"id":70,"iid":7}""");
        _gitLab.Reply("""{"approved_by":[{"user":{"id":ID}}]}""".Replace("ID", gitLabUserId.ToString()));
    }

    private void ReplyWithNothingElse()
    {
        _gitLab.Reply("[]");
        _gitLab.Reply("{}");
    }

    private GitLabProjectConnector Projects() => new(_gitLab, new SingleConnection(_config));
    private GitLabBranchClient Branches() => new(Projects(), new TaskRiteMetrics());
    private GitLabMergeRequestClient MergeRequests() => new(Projects(), new SingleConnection(_config), _tokenOwner);
    private GitLabPipelineClient Pipelines() => new(Projects());

    private sealed class SingleConnection(ProductGitIntegrationRecord config) : IGitLabConnectionStore
    {
        public Task<ProductGitIntegrationRecord?> GetProductConfigWithTokenAsync(int productId, int? configId = null) => Task.FromResult<ProductGitIntegrationRecord?>(config);
        public Task<List<ProductGitIntegrationDto>> GetProductConfigsAsync(int productId) => throw new NotSupportedException();
        public Task SaveProductConfigsAsync(int productId, List<ProductGitIntegrationItemRequest> configs) => throw new NotSupportedException();
        public Task DeleteProductConfigAsync(int productId, int configId) => throw new NotSupportedException();
    }

    private sealed class AllowAll : IGitLabEgressPolicy
    {
        public OutboundEgressOptions NetworkOptions => new();

        public Task<OutboundUrlValidationResult> ValidateAsync(string? url, bool baseUrl = false, CancellationToken cancellationToken = default)
            => Task.FromResult(OutboundUrlValidationResult.Allowed(new Uri(url!), []));
    }

    /// <summary>A log of the given length that does not tell its length.</summary>
    private sealed class EndlessLog(int length) : Stream
    {
        private int _position;

        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = Math.Min(count, length - _position);
            buffer.AsSpan(offset, read).Fill((byte)'x');
            _position += read;
            return read;
        }
    }

    private sealed class GitLabStub : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Queue<Func<HttpResponseMessage>> _replies = new();
        public List<string> Requests { get; } = [];

        public void Reply(string body, HttpStatusCode status = HttpStatusCode.OK)
            => _replies.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

        public void Reply(Stream body)
            => _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });

        public void Fail(Exception error) => _replies.Enqueue(() => throw error);

        public HttpClient CreateClient(string name)
        {
            Assert.Equal("GitLab", name);
            return new HttpClient(this, disposeHandler: false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var line = $"{request.Method} {request.RequestUri!.AbsoluteUri}";
            if (request.Headers.Authorization is { Scheme: "Bearer", Parameter: "synthetic-token" })
                line += " bearer";
            if (request.Headers.TryGetValues("PRIVATE-TOKEN", out var tokens) && tokens.Single() == "synthetic-token")
                line += " private";
            if (request.Content != null)
                line += " " + await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(line);
            return _replies.Dequeue()();
        }
    }
}
