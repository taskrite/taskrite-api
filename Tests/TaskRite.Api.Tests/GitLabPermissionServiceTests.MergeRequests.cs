using System.Reflection;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>The permissions that merge request actions ask for, and that nothing reaches GitLab without them.</summary>
public sealed partial class GitLabPermissionServiceTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const int NewestConfig = 8;
    private const int OlderConfig = 7;

    [Fact]
    public async Task Commit_diff_obeys_the_deny_of_the_repository_it_reads()
    {
        var (service, gitLab) = MergeRequests(repository =>
        {
            repository.ProductStates[(10, 42)] = States(GitLabPermissionKeys.MergeRequestView, GitLabPermissionStates.Allow);
            repository.RepositoryStates[(10, 42, NewestConfig)] = States(GitLabPermissionKeys.MergeRequestView, GitLabPermissionStates.Deny);
        });

        var result = await service.GetCommitDiffAsync(10, Commit, "main");

        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.Empty(gitLab.Calls);
    }

    [Fact]
    public async Task Commit_diff_reads_exactly_the_repository_that_was_authorized()
    {
        var (service, gitLab) = MergeRequests(repository =>
            repository.RepositoryStates[(10, 42, NewestConfig)] = States(GitLabPermissionKeys.MergeRequestView, GitLabPermissionStates.Allow));

        var result = await service.GetCommitDiffAsync(10, Commit, "main");

        Assert.Equal("diff", result.Value);
        Assert.Equal($"GetCommitDiffAsync 10 main {Commit} {NewestConfig}", Assert.Single(gitLab.Calls));
    }

    [Theory]
    [InlineData("../../../../user")]
    [InlineData("..%2F..%2Fuser")]
    [InlineData("0123456789abcdef?x=")]
    [InlineData("main")]
    [InlineData("abcdef")]
    [InlineData("0123456789abcdef\n")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Commit_diff_refuses_anything_but_a_commit_id(string? sha)
    {
        var (service, gitLab) = MergeRequests(repository => repository.GitLabAdministrators.Add((10, 42)));

        var result = await service.GetCommitDiffAsync(10, sha!, "main");

        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Empty(gitLab.Calls);
    }

    [Theory]
    [InlineData(GitLabPermissionStates.Allow, GitLabPermissionStates.Deny, false)]
    [InlineData(GitLabPermissionStates.Deny, GitLabPermissionStates.Allow, false)]
    [InlineData(GitLabPermissionStates.Allow, GitLabPermissionStates.Allow, true)]
    public async Task Rejecting_needs_the_review_and_the_close_permission(string review, string close, bool allowed)
    {
        var (service, gitLab) = MergeRequests(repository => repository.ProductStates[(10, 42)] = new Dictionary<string, string>
        {
            [GitLabPermissionKeys.MergeRequestReview] = review,
            [GitLabPermissionKeys.MergeRequestClose] = close
        });

        var result = await service.RejectMergeRequestAsync(10, OlderConfig, 3);

        Assert.Equal(allowed, result.Succeeded);
        Assert.Equal(allowed ? 1 : 0, gitLab.Calls.Count);
    }

    private static Dictionary<string, string> States(string permission, string state) => new() { [permission] = state };

    private static (GitLabMergeRequestService Service, RecordingGitLab GitLab) MergeRequests(Action<FakeGitLabPermissionRepository> configure)
    {
        var permissions = CreateService(repository =>
        {
            repository.ProductMembers.Add((10, 42));
            repository.ProductConfigs[10] = new[] { OlderConfig, NewestConfig };
            configure(repository);
        });
        var gitLab = new RecordingGitLab();
        return (new GitLabMergeRequestService(permissions,
            Proxy.Of<IGitLabConnectionStore>(gitLab), Proxy.Of<IGitLabBranchClient>(gitLab), Proxy.Of<IGitLabMergeRequestClient>(gitLab)), gitLab);
    }

    private sealed class RecordingGitLab
    {
        public List<string> Calls { get; } = [];

        public object Answer(MethodInfo method, object?[] arguments)
        {
            // The store lists the newest connection first and calls no GitLab server.
            if (method.Name == nameof(IGitLabConnectionStore.GetProductConfigsAsync))
                return Task.FromResult(new List<ProductGitIntegrationDto> { new() { Id = NewestConfig }, new() { Id = OlderConfig } });
            Calls.Add($"{method.Name} {string.Join(' ', arguments)}");
            return method.Name switch
            {
                nameof(IGitLabBranchClient.GetCommitDiffAsync) => Task.FromResult<string?>("diff"),
                nameof(IGitLabMergeRequestClient.RejectMergeRequestAsync) => Task.FromResult(true),
                _ => throw new NotSupportedException(method.Name)
            };
        }
    }

    public class Proxy : DispatchProxy
    {
        private Func<MethodInfo, object?[], object> _answer = null!;

        internal static T Of<T>(object target) where T : class
        {
            var proxy = Create<T, Proxy>();
            ((Proxy)(object)proxy)._answer = ((RecordingGitLab)target).Answer;
            return proxy;
        }

        protected override object Invoke(MethodInfo? method, object?[]? arguments) => _answer(method!, arguments ?? []);
    }
}
