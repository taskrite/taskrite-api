using System.Reflection;
using Microsoft.Extensions.Caching.Memory;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>Which stored connections a save request changes.</summary>
public sealed class GitLabConnectionSaveTests
{
    private const int ProductId = 9;
    private readonly Connections _connections = new();

    [Fact]
    public async Task Older_body_without_id_updates_the_only_connection()
    {
        _connections.Stored.Add(Stored(3));

        var result = await Service().SaveConfigAsync(ProductId, OlderBody());

        Assert.True(result.Succeeded);
        Assert.Equal(3, Assert.Single(_connections.Saved!).Id);
    }

    [Fact]
    public async Task Older_body_without_id_creates_the_first_connection()
    {
        var result = await Service().SaveConfigAsync(ProductId, OlderBody());

        Assert.True(result.Succeeded);
        Assert.Null(Assert.Single(_connections.Saved!).Id);
    }

    [Fact]
    public async Task Older_body_without_id_is_refused_when_it_does_not_tell_which_connection_it_means()
    {
        _connections.Stored.AddRange([Stored(3), Stored(4)]);

        var result = await Service().SaveConfigAsync(ProductId, OlderBody());

        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Contains("more than one GitLab connection", result.Message);
        Assert.Null(_connections.Saved);
    }

    [Fact]
    public async Task Listed_connections_keep_their_own_ids()
    {
        _connections.Stored.AddRange([Stored(3), Stored(4)]);
        var request = new UpsertProductGitIntegrationRequest { Configs = [Item(4), Item(null)] };

        var result = await Service().SaveConfigAsync(ProductId, request);

        Assert.True(result.Succeeded);
        Assert.Equal([4, null], _connections.Saved!.Select(item => item.Id));
    }

    private GitLabIntegrationManagementService Service() => new(
        new SignedInUser(),
        Allowing<IGitLabIntegrationAccessRepository>(),
        _connections,
        Allowing<IGitLabPermissionService>(),
        Allowing<IAuditLogService>(),
        new MemoryCache(new MemoryCacheOptions()),
        new AnyAddress());

    private static UpsertProductGitIntegrationRequest OlderBody() => new()
    {
        BaseUrl = "https://gitlab.fixture.test",
        ProjectName = "fixture",
        ProjectId = "42",
        PersonalAccessToken = "synthetic-token"
    };

    private static ProductGitIntegrationItemRequest Item(int? id) => new()
    {
        Id = id,
        BaseUrl = "https://gitlab.fixture.test",
        ProjectName = "fixture",
        ProjectId = "42"
    };

    private static ProductGitIntegrationDto Stored(int id) => new() { Id = id, ProductId = ProductId, BaseUrl = "https://gitlab.fixture.test", ProjectId = "42", HasToken = true };

    private static T Allowing<T>() where T : class => DispatchProxy.Create<T, AllowingProxy>();

    public class AllowingProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IGitLabIntegrationAccessRepository.HasProductAccessAsync) => Task.FromResult(true),
            nameof(IGitLabPermissionService.AuthorizeAsync) => Task.FromResult(OperationResult.Success()),
            nameof(IAuditLogService.RecordAsync) => Task.CompletedTask,
            _ => throw new NotSupportedException(method.Name)
        };
    }

    private sealed class SignedInUser : ICurrentUserService
    {
        public int UserId => 42;
        public bool IsAuthenticated => true;
    }

    private sealed class AnyAddress : IGitLabEgressPolicy
    {
        public OutboundEgressOptions NetworkOptions => throw new NotSupportedException();

        public Task<OutboundUrlValidationResult> ValidateAsync(string? url, bool baseUrl = false, CancellationToken cancellationToken = default)
            => Task.FromResult(OutboundUrlValidationResult.Allowed(new Uri(url!), []));
    }

    private sealed class Connections : IGitLabConnectionStore
    {
        public List<ProductGitIntegrationDto> Stored { get; } = [];
        public List<ProductGitIntegrationItemRequest>? Saved { get; private set; }

        public Task<List<ProductGitIntegrationDto>> GetProductConfigsAsync(int productId) => Task.FromResult(Stored);

        public Task SaveProductConfigsAsync(int productId, List<ProductGitIntegrationItemRequest> configs)
        {
            Saved = configs;
            return Task.CompletedTask;
        }

        public Task<ProductGitIntegrationRecord?> GetProductConfigWithTokenAsync(int productId, int? configId = null) => throw new NotSupportedException();
        public Task DeleteProductConfigAsync(int productId, int configId) => throw new NotSupportedException("A save must not delete.");
    }
}
