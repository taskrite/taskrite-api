using Microsoft.Extensions.Caching.Memory;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.GitLabIntegrations;

public sealed class GitLabIntegrationManagementService : IGitLabIntegrationManagementService
{
    private static readonly TimeSpan ConfigCacheDuration = TimeSpan.FromMinutes(2);

    // Any of these permissions on a repository lets the user see that its connection exists.
    private static readonly string[] ConfigVisibilityPermissions =
        [GitLabPermissionKeys.RepositoryView, GitLabPermissionKeys.IntegrationManage, GitLabPermissionKeys.PermissionsManage];

    private readonly ICurrentUserService _currentUser;
    private readonly IGitLabIntegrationAccessRepository _accessRepository;
    private readonly IGitLabConnectionStore _connections;
    private readonly IGitLabPermissionService _gitLabPermissionService;
    private readonly IAuditLogService _auditLogService;
    private readonly IMemoryCache _cache;
    private readonly IGitLabEgressPolicy _egress;

    public GitLabIntegrationManagementService(
        ICurrentUserService currentUser,
        IGitLabIntegrationAccessRepository accessRepository,
        IGitLabConnectionStore connections,
        IGitLabPermissionService gitLabPermissionService,
        IAuditLogService auditLogService,
        IMemoryCache cache,
        IGitLabEgressPolicy egress)
    {
        _currentUser = currentUser;
        _accessRepository = accessRepository;
        _connections = connections;
        _gitLabPermissionService = gitLabPermissionService;
        _auditLogService = auditLogService;
        _cache = cache;
        _egress = egress;
    }

    public async Task<OperationResult<IReadOnlyCollection<ProductGitIntegrationDto>>> GetConfigAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await ValidateProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<ProductGitIntegrationDto>>();

        var cacheKey = GetConfigCacheKey(productId, _currentUser.UserId);
        if (_cache.TryGetValue(cacheKey, out IReadOnlyCollection<ProductGitIntegrationDto>? cachedConfigs) && cachedConfigs != null)
        {
            return OperationResult<IReadOnlyCollection<ProductGitIntegrationDto>>.Success(await FilterVisibleConfigsAsync(productId, cachedConfigs, cancellationToken));
        }

        var configs = await _connections.GetProductConfigsAsync(productId);
        // Cache unfiltered metadata in the existing product/user scope. Authorize every response.
        _cache.Set(cacheKey, configs, ConfigCacheDuration);
        return OperationResult<IReadOnlyCollection<ProductGitIntegrationDto>>.Success(await FilterVisibleConfigsAsync(productId, configs, cancellationToken));
    }

    public async Task<OperationResult<GitLabIntegrationSuccessResponseDto>> SaveConfigAsync(int productId, UpsertProductGitIntegrationRequest request, CancellationToken cancellationToken = default)
    {
        var access = await ValidateProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabIntegrationSuccessResponseDto>();

        var manageAccess = await _gitLabPermissionService.AuthorizeAsync(productId, null, GitLabPermissionKeys.IntegrationManage, cancellationToken);
        if (!manageAccess.Succeeded)
            return manageAccess.ToFailure<GitLabIntegrationSuccessResponseDto>();

        if (request == null)
            return OperationResult<GitLabIntegrationSuccessResponseDto>.Validation("Request data is required");

        request.ProductId = productId;
        var beforeConfigs = await _connections.GetProductConfigsAsync(productId);
        if (HasSingleConnectionBody(request) && beforeConfigs.Count > 1)
            return OperationResult<GitLabIntegrationSuccessResponseDto>.Validation("There is more than one GitLab connection; identify the one to update by Id in the configs list");

        var requestedConfigs = RequestedConfigs(request, beforeConfigs);
        var error = await FindOriginErrorAsync(requestedConfigs, beforeConfigs, cancellationToken) ?? FindMissingFieldError(request);
        if (error != null)
            return OperationResult<GitLabIntegrationSuccessResponseDto>.Validation(error);

        await _connections.SaveProductConfigsAsync(productId, requestedConfigs);

        InvalidateConfigCache(productId);
        var afterConfigs = await _connections.GetProductConfigsAsync(productId);
        foreach (var entry in GitLabConnectionAudit.ForSave(productId, beforeConfigs, afterConfigs, requestedConfigs))
            await _auditLogService.RecordAsync(entry, cancellationToken);

        return Saved("GitLab connections saved");
    }

    public async Task<OperationResult<GitLabIntegrationSuccessResponseDto>> DeleteConfigAsync(int productId, int configId, CancellationToken cancellationToken = default)
    {
        var access = await ValidateProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabIntegrationSuccessResponseDto>();

        var manageAccess = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.IntegrationManage, cancellationToken);
        if (!manageAccess.Succeeded)
            return manageAccess.ToFailure<GitLabIntegrationSuccessResponseDto>();

        var beforeConfigs = await _connections.GetProductConfigsAsync(productId);
        var removedConfig = beforeConfigs.FirstOrDefault(config => config.Id == configId);
        await _connections.DeleteProductConfigAsync(productId, configId);
        InvalidateConfigCache(productId);
        if (removedConfig != null)
            await _auditLogService.RecordAsync(GitLabConnectionAudit.ForRemoval(productId, removedConfig), cancellationToken);

        return Saved("GitLab connection removed");
    }

    private static OperationResult<GitLabIntegrationSuccessResponseDto> Saved(string message)
        => OperationResult<GitLabIntegrationSuccessResponseDto>.Success(new GitLabIntegrationSuccessResponseDto
        {
            Message = message,
            Success = true
        });

    // A request carries either a list of connections or, from older clients, one connection in its own fields.
    private static bool HasSingleConnectionBody(UpsertProductGitIntegrationRequest request) => request.Configs is not { Count: > 0 };

    private static List<ProductGitIntegrationItemRequest> RequestedConfigs(
        UpsertProductGitIntegrationRequest request,
        IReadOnlyCollection<ProductGitIntegrationDto> savedConfigs)
    {
        if (!HasSingleConnectionBody(request))
            return request.Configs!;

        return new List<ProductGitIntegrationItemRequest>
        {
            new()
            {
                // The older body has no id: it means the only connection of the product, or its first one.
                Id = savedConfigs.SingleOrDefault()?.Id,
                BaseUrl = request.BaseUrl ?? string.Empty,
                ProjectName = request.ProjectName,
                ProjectId = request.ProjectId ?? string.Empty,
                PersonalAccessToken = request.PersonalAccessToken,
                DefaultBranch = request.DefaultBranch,
                IsActive = request.IsActive
            }
        };
    }

    private async Task<string?> FindOriginErrorAsync(
        IEnumerable<ProductGitIntegrationItemRequest> requestedConfigs,
        IReadOnlyCollection<ProductGitIntegrationDto> savedConfigs,
        CancellationToken cancellationToken)
    {
        foreach (var item in requestedConfigs)
        {
            var validation = await _egress.ValidateAsync(item.BaseUrl, baseUrl: true, cancellationToken);
            if (!validation.IsAllowed)
                return validation.Reason;

            // A stored token must never be sent to a host it was not entered for.
            var previous = savedConfigs.FirstOrDefault(config => config.Id == item.Id);
            if (previous?.HasToken == true
                && GitLabTokenInput.IsUnchanged(item.PersonalAccessToken)
                && !GitLabEgressPolicy.SameOrigin(previous.BaseUrl, item.BaseUrl))
                return "Changing the GitLab origin requires a new token.";
        }

        return null;
    }

    private static string? FindMissingFieldError(UpsertProductGitIntegrationRequest request)
    {
        if (!HasSingleConnectionBody(request))
        {
            var incomplete = request.Configs!.Any(item =>
                string.IsNullOrWhiteSpace(item.BaseUrl) ||
                string.IsNullOrWhiteSpace(item.ProjectName) ||
                string.IsNullOrWhiteSpace(item.ProjectId));
            return incomplete ? "Every config requires BaseUrl and ProjectId" : null;
        }

        var singleIncomplete = string.IsNullOrWhiteSpace(request.BaseUrl) ||
            string.IsNullOrWhiteSpace(request.ProjectName) ||
            string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.PersonalAccessToken);
        return singleIncomplete ? "BaseUrl, ProjectName, ProjectId and PersonalAccessToken are required" : null;
    }

    private async Task<List<ProductGitIntegrationDto>> FilterVisibleConfigsAsync(int productId, IReadOnlyCollection<ProductGitIntegrationDto> configs, CancellationToken cancellationToken)
    {
        var visible = new HashSet<int>();
        foreach (var permission in ConfigVisibilityPermissions)
        {
            var allowed = await _gitLabPermissionService.GetAuthorizedConfigIdsAsync(productId, permission, cancellationToken);
            if (!allowed.Succeeded)
                continue;
            foreach (var configId in allowed.Value ?? Array.Empty<int>())
                visible.Add(configId);
        }

        return configs.Where(config => visible.Contains(config.Id)).ToList();
    }

    private string GetConfigCacheKey(int productId, int userId)
    {
        var version = _cache.GetOrCreate(GetConfigCacheVersionKey(productId), entry =>
        {
            entry.Priority = CacheItemPriority.NeverRemove;
            return 1L;
        });

        return $"gitlab-config:{productId}:{userId}:{version}";
    }

    private void InvalidateConfigCache(int productId)
    {
        _cache.Set(GetConfigCacheVersionKey(productId), DateTimeOffset.UtcNow.Ticks, new MemoryCacheEntryOptions
        {
            Priority = CacheItemPriority.NeverRemove
        });
    }

    private static string GetConfigCacheVersionKey(int productId)
    {
        return $"gitlab-config:version:{productId}";
    }

    private async Task<OperationResult> ValidateProductAccessAsync(int productId, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();
        return await _accessRepository.HasProductAccessAsync(productId, _currentUser.UserId, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.Forbidden();
    }
}
