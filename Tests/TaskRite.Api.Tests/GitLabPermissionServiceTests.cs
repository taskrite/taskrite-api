using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed partial class GitLabPermissionServiceTests
{
    [Fact]
    public async Task AuthorizeAsync_MissingPermissionRecord_DefaultsToForbidden()
    {
        var service = CreateService(repository =>
        {
            repository.ProductMembers.Add((10, 42));
            repository.ProductConfigs[10] = new[] { 7 };
        });

        var result = await service.AuthorizeAsync(10, 7, GitLabPermissionKeys.RepositoryView);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task AuthorizeAsync_RepositoryAllow_GrantsOnlyThatRepository()
    {
        var service = CreateService(repository =>
        {
            repository.ProductMembers.Add((10, 42));
            repository.ProductConfigs[10] = new[] { 7, 8 };
            repository.RepositoryStates[(10, 42, 7)] = new Dictionary<string, string>
            {
                [GitLabPermissionKeys.RepositoryView] = GitLabPermissionStates.Allow
            };
        });

        var allowed = await service.AuthorizeAsync(10, 7, GitLabPermissionKeys.RepositoryView);
        var deniedOtherRepository = await service.AuthorizeAsync(10, 8, GitLabPermissionKeys.RepositoryView);

        Assert.True(allowed.Succeeded);
        Assert.False(deniedOtherRepository.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, deniedOtherRepository.ErrorType);
    }

    [Fact]
    public async Task AuthorizeAsync_ConfigFromAnotherProduct_IsNotFound()
    {
        var service = CreateService(repository =>
        {
            repository.ProductMembers.Add((10, 42));
            repository.ProductMembers.Add((20, 42));
            repository.ProductConfigs[10] = new[] { 7 };
            repository.ProductConfigs[20] = new[] { 8 };
            repository.RepositoryStates[(20, 42, 8)] = new Dictionary<string, string>
            {
                [GitLabPermissionKeys.RepositoryView] = GitLabPermissionStates.Allow
            };
        });

        var result = await service.AuthorizeAsync(10, 8, GitLabPermissionKeys.RepositoryView);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.NotFound, result.ErrorType);
    }

    [Fact]
    public async Task AuthorizeAsync_ProductGitLabAdministrator_HasImplicitRepositoryPermissions()
    {
        var service = CreateService(repository =>
        {
            repository.ProductMembers.Add((10, 42));
            repository.GitLabAdministrators.Add((10, 42));
            repository.ProductConfigs[10] = new[] { 7 };
        });

        var result = await service.AuthorizeAsync(10, 7, GitLabPermissionKeys.TaskLink);

        Assert.True(result.Succeeded);
    }

    private static GitLabPermissionService CreateService(Action<FakeGitLabPermissionRepository> configure)
    {
        var repository = new FakeGitLabPermissionRepository();
        configure(repository);
        return new GitLabPermissionService(new FakeCurrentUserService(42), repository, new FakeAuditLogService());
    }

    private sealed class FakeCurrentUserService : ICurrentUserService
    {
        public FakeCurrentUserService(int userId)
        {
            UserId = userId;
        }

        public int UserId { get; }
        public bool IsAuthenticated => UserId > 0;
    }

    private sealed class FakeAuditLogService : IAuditLogService
    {
        public Task RecordAsync(AuditLogEntryRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<OperationResult<PagedAuditLogResultDto>> GetProductAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<OperationResult<PagedAuditLogResultDto>> GetDepartmentAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<OperationResult<ProductAuditLogDetailDto>> GetAuditLogDetailAsync(int productId, long auditLogId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<OperationResult<ProductAuditLogDetailDto>> GetDepartmentAuditLogDetailAsync(
            int productId,
            int departmentId,
            long auditLogId,
            CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    private sealed class FakeGitLabPermissionRepository : IGitLabPermissionRepository
    {
        public HashSet<(int ProductId, int UserId)> ProductMembers { get; } = new();
        public HashSet<(int ProductId, int UserId)> GitLabAdministrators { get; } = new();
        public Dictionary<int, IReadOnlyCollection<int>> ProductConfigs { get; } = new();
        public Dictionary<(int ProductId, int UserId), IReadOnlyDictionary<string, string>> ProductStates { get; } = new();
        public Dictionary<(int ProductId, int UserId, int ConfigId), IReadOnlyDictionary<string, string>> RepositoryStates { get; } = new();

        public Task<bool> IsProductMemberAsync(int productId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(ProductMembers.Contains((productId, userId)));

        public Task<bool> IsProductGitLabAdministratorAsync(int productId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(GitLabAdministrators.Contains((productId, userId)));

        public Task<bool> ConfigBelongsToProductAsync(int productId, int configId, CancellationToken cancellationToken = default)
            => Task.FromResult(ProductConfigs.TryGetValue(productId, out var configIds) && configIds.Contains(configId));

        public Task<IReadOnlyCollection<int>> GetProductConfigIdsAsync(int productId, CancellationToken cancellationToken = default)
            => Task.FromResult(ProductConfigs.GetValueOrDefault(productId) ?? Array.Empty<int>());

        public Task<IReadOnlyDictionary<string, string>> GetProductPermissionStatesAsync(int productId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(ProductStates.GetValueOrDefault((productId, userId)) ?? new Dictionary<string, string>());

        public Task<IReadOnlyDictionary<string, string>> GetRepositoryPermissionStatesAsync(int productId, int userId, int configId, CancellationToken cancellationToken = default)
            => Task.FromResult(RepositoryStates.GetValueOrDefault((productId, userId, configId)) ?? new Dictionary<string, string>());

        public Task SavePermissionStatesAsync(
            int productId,
            int userId,
            int? configId,
            IReadOnlyDictionary<string, string> states,
            int actorUserId,
            CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }
}
