using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Dashboard.Models;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Application.Dashboard;

public sealed class DashboardService : IDashboardService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly IDashboardRepository _repository;
    private readonly IGitLabPermissionService _gitLabPermissionService;

    public DashboardService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        IDashboardRepository repository,
        IGitLabPermissionService gitLabPermissionService)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _gitLabPermissionService = gitLabPermissionService;
    }

    public async Task<OperationResult<DashboardStatsDto>> GetStatsAsync(int productId, CancellationToken cancellationToken = default, DashboardQuery? query = null)
    {
        query ??= new();
        if (!query.IsValid)
            return OperationResult<DashboardStatsDto>.Validation("Invalid dashboard period or department");
        var access = await ValidateAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<DashboardStatsDto>();
        var scope = await _repository.GetAccessSnapshotAsync(productId, _currentUser.UserId, cancellationToken);
        if (!scope.ProductAccessible || !scope.CanSelect(query.DepartmentId))
            return ScopeDenied<DashboardStatsDto>();
        return OperationResult<DashboardStatsDto>.Success(await _repository.GetScopedStatsAsync(productId, _currentUser.UserId, query, scope, cancellationToken));
    }

    public async Task<OperationResult<DashboardContextDto>> GetContextAsync(int productId, CancellationToken cancellationToken = default, int? departmentId = null)
    {
        var access = await ValidateAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<DashboardContextDto>();
        var scope = await _repository.GetAccessSnapshotAsync(productId, _currentUser.UserId, cancellationToken);
        if (!scope.ProductAccessible || !scope.CanSelect(departmentId))
            return ScopeDenied<DashboardContextDto>();

        var department = scope.Department(departmentId);
        var capabilities = await ResolveCapabilitiesAsync(productId, scope, cancellationToken);
        var eligible = DashboardWidgetCatalog.EligibleFor(department.CategoryCode, capabilities);
        var defaults = DashboardLayoutBuilder.BuildDefault(eligible, scope.Position);
        var layout = await _repository.GetUserLayoutAsync(productId, _currentUser.UserId, department.CategoryCode, cancellationToken) ?? defaults;
        return OperationResult<DashboardContextDto>.Success(new()
        {
            ActiveDepartment = department,
            Departments = scope.Departments,
            Position = scope.Position,
            IsProductManager = scope.TeamRead,
            Permissions = capabilities,
            EligibleWidgets = eligible,
            DefaultLayout = defaults,
            Layout = DashboardLayoutBuilder.Sanitize(layout, eligible)
        });
    }

    public async Task<OperationResult<DashboardLayoutDto>> SaveLayoutAsync(int productId, SaveDashboardLayoutRequest request, CancellationToken cancellationToken = default)
    {
        var access = await ValidateAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<DashboardLayoutDto>();
        if (request?.Layout is null)
            return OperationResult<DashboardLayoutDto>.Validation("Layout is required");
        var scope = await _repository.GetAccessSnapshotAsync(productId, _currentUser.UserId, cancellationToken);
        if (!scope.ProductAccessible || !scope.CanSelect(request.DepartmentId))
            return ScopeDenied<DashboardLayoutDto>();
        var department = scope.Department(request.DepartmentId);
        if (!MatchesCategory(request.DepartmentCategoryCode, department))
            return CategoryMismatch();

        var capabilities = await ResolveCapabilitiesAsync(productId, scope, cancellationToken);
        var eligible = DashboardWidgetCatalog.EligibleFor(department.CategoryCode, capabilities);
        var layout = DashboardLayoutBuilder.Sanitize(request.Layout, eligible);
        var previous = await _repository.GetUserLayoutAsync(productId, _currentUser.UserId, department.CategoryCode, cancellationToken);
        if (previous is not null)
            layout.Widgets.AddRange(InaccessibleWidgets(previous, eligible));

        var failure = await StoreLayoutAsync(productId, department.CategoryCode, layout, "Dashboard layout changed elsewhere. Refresh before saving.", cancellationToken);
        return failure ?? OperationResult<DashboardLayoutDto>.Success(DashboardLayoutBuilder.Sanitize(layout, eligible));
    }

    public async Task<OperationResult<DashboardLayoutDto>> ResetLayoutAsync(int productId, string? departmentCategoryCode = null, CancellationToken cancellationToken = default, int? departmentId = null)
    {
        var access = await ValidateAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<DashboardLayoutDto>();
        var scope = await _repository.GetAccessSnapshotAsync(productId, _currentUser.UserId, cancellationToken);
        if (!scope.ProductAccessible || !scope.CanSelect(departmentId))
            return ScopeDenied<DashboardLayoutDto>();
        var department = scope.Department(departmentId);
        if (!MatchesCategory(departmentCategoryCode, department))
            return CategoryMismatch();

        var capabilities = await ResolveCapabilitiesAsync(productId, scope, cancellationToken);
        var defaults = DashboardLayoutBuilder.BuildDefault(DashboardWidgetCatalog.EligibleFor(department.CategoryCode, capabilities), scope.Position);
        var previous = await _repository.GetUserLayoutAsync(productId, _currentUser.UserId, department.CategoryCode, cancellationToken);
        defaults.Version = previous?.Version ?? 0;

        var failure = await StoreLayoutAsync(productId, department.CategoryCode, defaults, "Dashboard layout changed elsewhere. Refresh before resetting.", cancellationToken);
        return failure ?? OperationResult<DashboardLayoutDto>.Success(defaults);
    }

    private async Task<OperationResult> ValidateAccessAsync(int productId, CancellationToken cancellationToken)
    {
        if (productId <= 0)
            return OperationResult.Validation("Product ID is required");
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Forbidden("Invalid token");
        return await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.Forbidden("You do not have access to this product");
    }

    private async Task<string[]> ResolveCapabilitiesAsync(int productId, DashboardAccessSnapshot scope, CancellationToken cancellationToken)
    {
        var capabilities = new HashSet<string>(scope.Capabilities, StringComparer.OrdinalIgnoreCase);
        var authorizedGitLabConfigs = await _gitLabPermissionService.GetAuthorizedConfigIdsAsync(productId, GitLabPermissionKeys.RepositoryView, cancellationToken);
        if (scope.TaskRead && authorizedGitLabConfigs.Succeeded && authorizedGitLabConfigs.Value is { Count: > 0 })
        {
            capabilities.Add(GitLabPermissionKeys.RepositoryView);
            capabilities.Add(DashboardWidgetCatalog.DevelopmentFlowCapability);
        }

        return capabilities.ToArray();
    }

    /// <summary>Returns null when the layout was stored, otherwise the failure to report.</summary>
    private async Task<OperationResult<DashboardLayoutDto>?> StoreLayoutAsync(int productId, string categoryCode, DashboardLayoutDto layout, string conflictMessage, CancellationToken cancellationToken)
    {
        try
        {
            await _repository.SaveUserLayoutAsync(productId, _currentUser.UserId, categoryCode, layout, cancellationToken);
            return null;
        }
        catch (DashboardLayoutConflictException)
        {
            return OperationResult<DashboardLayoutDto>.Conflict(conflictMessage);
        }
    }

    /// <summary>
    /// Stored preferences for widgets the user cannot see right now. They are kept so that they come back with the
    /// access, and taken from storage only: the client cannot edit them.
    /// </summary>
    private static IEnumerable<DashboardLayoutWidgetDto> InaccessibleWidgets(DashboardLayoutDto stored, IReadOnlyCollection<DashboardWidgetDto> eligible)
    {
        var eligibleKeys = eligible.Select(widget => widget.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return stored.Widgets.Where(widget => DashboardWidgetCatalog.IsKnown(widget.Key) && !eligibleKeys.Contains(widget.Key));
    }

    private static bool MatchesCategory(string? requestedCategoryCode, DashboardDepartmentContextDto department)
        => string.IsNullOrWhiteSpace(requestedCategoryCode) || requestedCategoryCode.Equals(department.CategoryCode, StringComparison.OrdinalIgnoreCase);

    private static OperationResult<T> ScopeDenied<T>() => OperationResult<T>.Forbidden("Dashboard scope denied");

    private static OperationResult<DashboardLayoutDto> CategoryMismatch()
        => OperationResult<DashboardLayoutDto>.Forbidden("Dashboard layout category does not match the current user context");
}
