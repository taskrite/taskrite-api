using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.GitLabIntegrations;

public sealed class GitLabPermissionService : IGitLabPermissionService
{
    private static readonly IReadOnlyCollection<GitLabPermissionDefinitionDto> Catalog = new[]
    {
        Definition(GitLabPermissionKeys.RepositoryView, "Repository", "View repository", "See connected repository metadata."),
        Definition(GitLabPermissionKeys.MergeRequestView, "Merge Requests", "View merge requests", "Read merge request lists, details, commits, diffs, and discussions."),
        Definition(GitLabPermissionKeys.MergeRequestCreate, "Merge Requests", "Create merge requests", "Create merge requests using the configured integration token."),
        Definition(GitLabPermissionKeys.MergeRequestComment, "Merge Requests", "Comment", "Create general and inline merge request discussions."),
        Definition(GitLabPermissionKeys.MergeRequestReview, "Merge Requests", "Review", "Approve, request changes, resolve, or reopen review discussions."),
        Definition(GitLabPermissionKeys.MergeRequestMerge, "Merge Requests", "Merge", "Merge permitted merge requests."),
        Definition(GitLabPermissionKeys.MergeRequestClose, "Merge Requests", "Close", "Close permitted merge requests."),
        Definition(GitLabPermissionKeys.PipelineView, "Pipelines", "View pipelines", "Read pipeline and job metadata."),
        Definition(GitLabPermissionKeys.PipelineLogsView, "Pipelines", "View job logs", "Read CI job traces."),
        Definition(GitLabPermissionKeys.PipelineRetry, "Pipelines", "Retry jobs", "Retry failed or completed jobs."),
        Definition(GitLabPermissionKeys.PipelineCancel, "Pipelines", "Cancel pipelines", "Cancel running pipelines."),
        Definition(GitLabPermissionKeys.PipelinePlay, "Pipelines", "Play manual jobs", "Run manual jobs."),
        Definition(GitLabPermissionKeys.ArtifactView, "Artifacts", "View artifacts", "See artifact metadata."),
        Definition(GitLabPermissionKeys.ArtifactDownload, "Artifacts", "Download artifacts", "Download job artifacts through TaskRite."),
        Definition(GitLabPermissionKeys.TaskLink, "Task Associations", "Link tasks", "Link GitLab merge requests to TaskRite tasks."),
        Definition(GitLabPermissionKeys.TaskUnlink, "Task Associations", "Unlink tasks", "Remove TaskRite task links."),
        Definition(GitLabPermissionKeys.IntegrationManage, "Administration", "Manage integrations", "Create, update, or remove GitLab repository connections."),
        Definition(GitLabPermissionKeys.PermissionsManage, "Administration", "Manage GitLab permissions", "Assign GitLab permissions to product members.")
    };

    private readonly ICurrentUserService _currentUser;
    private readonly IGitLabPermissionRepository _repository;
    private readonly IAuditLogService _auditLogService;

    public GitLabPermissionService(ICurrentUserService currentUser, IGitLabPermissionRepository repository, IAuditLogService auditLogService)
    {
        _currentUser = currentUser;
        _repository = repository;
        _auditLogService = auditLogService;
    }

    public IReadOnlyCollection<GitLabPermissionDefinitionDto> GetCatalog() => Catalog;

    public async Task<OperationResult<GitLabPermissionSetDto>> GetPermissionSetAsync(int productId, int userId, int? configId = null, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeAsync(productId, configId, GitLabPermissionKeys.PermissionsManage, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabPermissionSetDto>();

        if (!await _repository.IsProductMemberAsync(productId, userId, cancellationToken))
            return OperationResult<GitLabPermissionSetDto>.NotFound("User not found in product.");

        return OperationResult<GitLabPermissionSetDto>.Success(await BuildPermissionSetAsync(productId, userId, configId, cancellationToken));
    }

    public async Task<OperationResult<GitLabPermissionSetDto>> UpdatePermissionSetAsync(UpdateGitLabPermissionsRequest request, CancellationToken cancellationToken = default)
    {
        if (request.ProductId <= 0 || request.UserId <= 0)
            return OperationResult<GitLabPermissionSetDto>.Validation("Invalid request.");

        var access = await AuthorizeAsync(request.ProductId, request.ConfigId, GitLabPermissionKeys.PermissionsManage, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabPermissionSetDto>();

        if (!await _repository.IsProductMemberAsync(request.ProductId, request.UserId, cancellationToken))
            return OperationResult<GitLabPermissionSetDto>.NotFound("User not found in product.");

        if (request.ConfigId.HasValue && !await _repository.ConfigBelongsToProductAsync(request.ProductId, request.ConfigId.Value, cancellationToken))
            return OperationResult<GitLabPermissionSetDto>.NotFound("Repository not found for product.");

        if (await _repository.IsProductGitLabAdministratorAsync(request.ProductId, request.UserId, cancellationToken))
            return OperationResult<GitLabPermissionSetDto>.Success(await BuildPermissionSetAsync(request.ProductId, request.UserId, request.ConfigId, cancellationToken));

        if (_currentUser.UserId == request.UserId)
            return OperationResult<GitLabPermissionSetDto>.Forbidden("Users cannot grant GitLab permissions to themselves.");

        var states = NormalizeStates(request.ConfigId, request.Permissions);
        if (states == null)
            return OperationResult<GitLabPermissionSetDto>.Validation("Invalid permission state.");

        var before = await BuildPermissionSetAsync(request.ProductId, request.UserId, request.ConfigId, cancellationToken);
        await _repository.SavePermissionStatesAsync(request.ProductId, request.UserId, request.ConfigId, states, _currentUser.UserId, cancellationToken);
        var after = await BuildPermissionSetAsync(request.ProductId, request.UserId, request.ConfigId, cancellationToken);

        await _auditLogService.RecordAsync(new AuditLogEntryRequest
        {
            ProductId = request.ProductId,
            Action = "GitLabPermissionsChanged",
            EntityType = "GitLabPermission",
            EntityId = request.ConfigId.HasValue ? $"{request.UserId}:{request.ConfigId.Value}" : request.UserId.ToString(),
            TargetUserId = request.UserId,
            Description = request.ConfigId.HasValue ? "Repository-level GitLab permissions changed." : "Product-level GitLab permissions changed.",
            OldValues = before.Permissions.ToDictionary(x => x.Permission, x => (object?)x.State),
            NewValues = after.Permissions.ToDictionary(x => x.Permission, x => (object?)x.State),
            ChangedFields = GitLabPermissionKeys.All,
            Severity = AuditSeverities.Warning,
            Metadata = new Dictionary<string, object?>
            {
                ["scope"] = request.ConfigId.HasValue ? "repository" : "product",
                ["configId"] = request.ConfigId
            }
        }, cancellationToken);

        return OperationResult<GitLabPermissionSetDto>.Success(after);
    }

    public async Task<OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>> GetCurrentUserEffectivePermissionsAsync(int productId, int? configId = null, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>.Unauthorized();
        if (!await _repository.IsProductMemberAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>.Forbidden();
        if (configId.HasValue && !await _repository.ConfigBelongsToProductAsync(productId, configId.Value, cancellationToken))
            return OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>.NotFound("Repository not found for product.");

        var set = await BuildPermissionSetAsync(productId, _currentUser.UserId, configId, cancellationToken);
        return OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>.Success(set.EffectivePermissions);
    }

    public async Task<OperationResult<GitLabEffectiveConfigSummaryDto>> GetEffectiveConfigsAsync(int productId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<GitLabEffectiveConfigSummaryDto>.Unauthorized();
        if (!await _repository.IsProductMemberAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<GitLabEffectiveConfigSummaryDto>.Forbidden();
        var configs = new List<GitLabEffectiveConfigDto>();
        foreach (var id in (await _repository.GetProductConfigIdsAsync(productId, cancellationToken)).Distinct())
        {
            if (!await _repository.ConfigBelongsToProductAsync(productId, id, cancellationToken))
                continue;
            var effective = await ResolveEffectiveAsync(productId, _currentUser.UserId, id, cancellationToken);
            if (effective[GitLabPermissionKeys.RepositoryView].Allowed || effective[GitLabPermissionKeys.MergeRequestView].Allowed)
                configs.Add(new GitLabEffectiveConfigDto(id, effective.Values.ToArray()));
        }
        if (!await _repository.IsProductMemberAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<GitLabEffectiveConfigSummaryDto>.Forbidden();
        return OperationResult<GitLabEffectiveConfigSummaryDto>.Success(new GitLabEffectiveConfigSummaryDto(1, productId, _currentUser.UserId, configs));
    }

    public async Task<OperationResult<IReadOnlyCollection<int>>> GetAuthorizedConfigIdsAsync(int productId, string permission, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<int>>.Unauthorized();
        if (!GitLabPermissionKeys.All.Contains(permission))
            return OperationResult<IReadOnlyCollection<int>>.Forbidden();
        if (!await _repository.IsProductMemberAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<IReadOnlyCollection<int>>.Forbidden();

        var configIds = await _repository.GetProductConfigIdsAsync(productId, cancellationToken);
        var allowed = new List<int>();
        foreach (var configId in configIds)
        {
            var effective = await ResolveEffectiveAsync(productId, _currentUser.UserId, configId, cancellationToken);
            if (effective.TryGetValue(permission, out var permissionState) && permissionState.Allowed)
                allowed.Add(configId);
        }

        return OperationResult<IReadOnlyCollection<int>>.Success(allowed);
    }

    public async Task<OperationResult> AuthorizeAsync(int productId, int? configId, string permission, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();
        if (!GitLabPermissionKeys.All.Contains(permission))
            return OperationResult.Forbidden();
        if (!await _repository.IsProductMemberAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden();
        if (configId.HasValue && !await _repository.ConfigBelongsToProductAsync(productId, configId.Value, cancellationToken))
            return OperationResult.NotFound("Repository not found for product.");

        var effective = await ResolveEffectiveAsync(productId, _currentUser.UserId, configId, cancellationToken);
        return effective.TryGetValue(permission, out var state) && state.Allowed
            ? OperationResult.Success()
            : OperationResult.Forbidden();
    }

    private async Task<GitLabPermissionSetDto> BuildPermissionSetAsync(int productId, int userId, int? configId, CancellationToken cancellationToken)
    {
        if (await _repository.IsProductGitLabAdministratorAsync(productId, userId, cancellationToken))
        {
            var adminEffective = BuildImplicitAdminEffectivePermissions(configId);
            return new GitLabPermissionSetDto
            {
                ProductId = productId,
                UserId = userId,
                ConfigId = configId,
                Permissions = GitLabPermissionKeys.All
                    .Select(key => new GitLabPermissionValueDto
                    {
                        Permission = key,
                        State = GitLabPermissionStates.Allow
                    })
                    .ToList(),
                EffectivePermissions = GitLabPermissionKeys.All.Select(key => adminEffective[key]).ToList()
            };
        }

        var productStates = await _repository.GetProductPermissionStatesAsync(productId, userId, cancellationToken);
        var repositoryStates = configId.HasValue
            ? await _repository.GetRepositoryPermissionStatesAsync(productId, userId, configId.Value, cancellationToken)
            : new Dictionary<string, string>();
        var effective = await ResolveEffectiveAsync(productId, userId, configId, cancellationToken);
        var rawStates = configId.HasValue ? repositoryStates : productStates;

        return new GitLabPermissionSetDto
        {
            ProductId = productId,
            UserId = userId,
            ConfigId = configId,
            Permissions = GitLabPermissionKeys.All
                .Select(key => new GitLabPermissionValueDto
                {
                    Permission = key,
                    State = rawStates.GetValueOrDefault(key) ?? (configId.HasValue ? GitLabPermissionStates.Inherit : GitLabPermissionStates.Deny)
                })
                .ToList(),
            EffectivePermissions = GitLabPermissionKeys.All.Select(key => effective[key]).ToList()
        };
    }

    private async Task<Dictionary<string, GitLabEffectivePermissionDto>> ResolveEffectiveAsync(int productId, int userId, int? configId, CancellationToken cancellationToken)
    {
        if (await _repository.IsProductGitLabAdministratorAsync(productId, userId, cancellationToken))
            return BuildImplicitAdminEffectivePermissions(configId);

        var productStates = await _repository.GetProductPermissionStatesAsync(productId, userId, cancellationToken);
        var repositoryStates = configId.HasValue
            ? await _repository.GetRepositoryPermissionStatesAsync(productId, userId, configId.Value, cancellationToken)
            : new Dictionary<string, string>();
        var result = new Dictionary<string, GitLabEffectivePermissionDto>();

        foreach (var key in GitLabPermissionKeys.All)
        {
            var repoState = repositoryStates.GetValueOrDefault(key);
            var productState = productStates.GetValueOrDefault(key);
            result[key] = ResolvePermission(key, configId, productState, repoState);
        }

        return result;
    }

    public static GitLabEffectivePermissionDto ResolvePermission(string key, int? configId, string? productState, string? repoState)
    {
        var source = "default";
        var state = GitLabPermissionStates.Deny;
        if (configId.HasValue && !string.IsNullOrWhiteSpace(repoState) && !string.Equals(repoState, GitLabPermissionStates.Inherit, StringComparison.OrdinalIgnoreCase))
        {
            state = repoState;
            source = "repository";
        }
        else if (!string.IsNullOrWhiteSpace(productState))
        {
            state = productState;
            source = "product";
        }

        return new()
        {
            Permission = key,
            ConfigId = configId,
            State = state,
            Source = source,
            Allowed = string.Equals(state, GitLabPermissionStates.Allow, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static Dictionary<string, GitLabEffectivePermissionDto> BuildImplicitAdminEffectivePermissions(int? configId)
    {
        return GitLabPermissionKeys.All.ToDictionary(
            key => key,
            key => new GitLabEffectivePermissionDto
            {
                Permission = key,
                State = GitLabPermissionStates.Allow,
                Allowed = true,
                Source = "product-admin",
                ConfigId = configId
            },
            StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyDictionary<string, string>? NormalizeStates(int? configId, IEnumerable<GitLabPermissionValueDto>? permissions)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in permissions ?? Enumerable.Empty<GitLabPermissionValueDto>())
        {
            if (!GitLabPermissionKeys.All.Contains(item.Permission))
                return null;
            var state = (item.State ?? string.Empty).Trim().ToLowerInvariant();
            var valid = configId.HasValue
                ? GitLabPermissionStates.IsValidRepositoryState(state)
                : GitLabPermissionStates.IsValidProductState(state);
            if (!valid)
                return null;
            result[item.Permission] = state;
        }

        foreach (var key in GitLabPermissionKeys.All)
        {
            if (!result.ContainsKey(key))
                result[key] = configId.HasValue ? GitLabPermissionStates.Inherit : GitLabPermissionStates.Deny;
        }

        return result;
    }

    private static GitLabPermissionDefinitionDto Definition(string key, string category, string label, string description)
        => new() { Key = key, Category = category, Label = label, Description = description };
}
