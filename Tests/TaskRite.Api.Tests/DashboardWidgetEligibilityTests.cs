using System.Text.Json;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Dashboard;
using TaskRite.Api.Application.Dashboard.Models;
using TaskRite.Api.Application.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DashboardWidgetEligibilityTests
{
    [Fact]
    public async Task SoftwareDepartmentWithoutGitLabPermissionCannotAccessDevelopmentFlow()
    {
        var service = CreateService("SOFTWARE", authorizedGitLabConfigIds: Array.Empty<int>());

        var result = await service.GetContextAsync(42);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain(result.Value!.EligibleWidgets, widget => widget.Key == "development-flow");
        Assert.DoesNotContain(result.Value.Layout.Widgets, widget => widget.Key == "development-flow");
    }

    [Fact]
    public async Task AuthorizedSalesUserCanAccessDevelopmentFlowWithoutCategoryGrantingItByDefault()
    {
        var service = CreateService("SALES", authorizedGitLabConfigIds: new[] { 7 });

        var result = await service.GetContextAsync(42);

        Assert.True(result.Succeeded);
        var developmentFlow = Assert.Single(result.Value!.EligibleWidgets, widget => widget.Key == "development-flow");
        Assert.False(developmentFlow.IsRecommended);
        Assert.Contains("dashboard.widget.development-flow", result.Value.Permissions);
        Assert.DoesNotContain(result.Value.Layout.Widgets, widget => widget.Key == "development-flow" && widget.Visible);
    }

    [Fact]
    public async Task DefaultLayoutUsesCompactWorkspaceGrid()
    {
        var service = CreateService("IT", authorizedGitLabConfigIds: Array.Empty<int>());

        var result = await service.GetContextAsync(42);

        Assert.True(result.Succeeded);
        Assert.Contains(result.Value!.EligibleWidgets, widget => widget.Key == "delivery-rhythm");
        Assert.Contains(result.Value.Layout.Widgets, widget => widget.Key == "personal-summary" && widget.X == 0 && widget.Y == 0 && widget.W == 12 && widget.H == 2);
        Assert.Contains(result.Value.Layout.Widgets, widget => widget.Key == "my-work" && widget.X == 0 && widget.Y == 2 && widget.W == 6 && widget.H == 4);
        Assert.Contains(result.Value.Layout.Widgets, widget => widget.Key == "quick-actions" && widget.Visible);
        Assert.Contains(result.Value.Layout.Widgets, widget => widget.Key == "delivery-rhythm" && widget.X == 6 && widget.Y == 2 && widget.W == 6 && widget.H == 4);
        Assert.Contains(result.Value.Layout.Widgets, widget => widget.Key == "department-insights" && widget.W == 6 && widget.H == 3);
        Assert.Contains(result.Value.Layout.Widgets, widget => widget.Key == "support-queue" && widget.Visible);
    }

    [Fact]
    public async Task UnauthorizedLayoutInjectionDropsRestrictedWidgetAndKeepsAllowedPreferences()
    {
        var repository = new FakeDashboardRepository("IT");
        var service = CreateService("IT", authorizedGitLabConfigIds: Array.Empty<int>(), repository);
        var request = new SaveDashboardLayoutRequest
        {
            DepartmentCategoryCode = "IT",
            Layout = new DashboardLayoutDto
            {
                Widgets =
                {
                    new() { Key = "development-flow", Visible = true, X = 0, Y = 0, W = 12, H = 4 },
                    new() { Key = "my-work", Visible = false, X = 6, Y = 4, W = 6, H = 3 },
                    new() { Key = "not-a-widget", Visible = true, X = 0, Y = 8, W = 6, H = 3 }
                }
            }
        };

        var result = await service.SaveLayoutAsync(42, request);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain(result.Value!.Widgets, widget => widget.Key == "development-flow");
        Assert.DoesNotContain(result.Value.Widgets, widget => widget.Key == "not-a-widget");
        Assert.Contains(result.Value.Widgets, widget => widget.Key == "my-work" && widget.Visible == false);
        Assert.NotNull(repository.SavedLayout);
        Assert.DoesNotContain(repository.SavedLayout!.Widgets, widget => widget.Key == "development-flow");
    }

    [Fact]
    public async Task PreviouslySavedRestrictedWidgetIsNotRenderedAfterPermissionRevocation()
    {
        var repository = new FakeDashboardRepository("SOFTWARE")
        {
            StoredLayout = new DashboardLayoutDto
            {
                Widgets =
                {
                    new() { Key = "development-flow", Visible = true, X = 0, Y = 0, W = 12, H = 4 },
                    new() { Key = "my-work", Visible = true, X = 0, Y = 4, W = 6, H = 3 }
                }
            }
        };
        var service = CreateService("SOFTWARE", authorizedGitLabConfigIds: Array.Empty<int>(), repository);

        var result = await service.GetContextAsync(42);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain(result.Value!.EligibleWidgets, widget => widget.Key == "development-flow");
        Assert.DoesNotContain(result.Value.Layout.Widgets, widget => widget.Key == "development-flow");
        Assert.Contains(result.Value.Layout.Widgets, widget => widget.Key == "my-work");
    }

    [Theory]
    [InlineData("IT")]
    [InlineData("BUSINESS_ANALYSIS")]
    [InlineData("PRODUCT")]
    [InlineData("ADMINISTRATION")]
    [InlineData("OTHER")]
    [InlineData("GENERAL")]
    public async Task StableCategoriesRecommendTaskWidgetsOnlyWhenAuthorized(string code)
    {
        var repository = new FakeDashboardRepository(code);
        var service = CreateService(code, Array.Empty<int>(), repository);
        var allowed = await service.GetContextAsync(42);
        Assert.Contains(allowed.Value!.EligibleWidgets, w => w.Key == "my-work" && w.IsRecommended);
        repository.TaskRead = false;
        var denied = await service.GetContextAsync(42);
        Assert.DoesNotContain(denied.Value!.EligibleWidgets, w => w.Key is "my-work" or "delivery-rhythm" or "development-flow");
    }

    [Fact]
    public async Task FinanceCategoryRecommendsPersonalTasksWithoutChangingCanonicalPermission()
    {
        var service = CreateService("FINANCE", Array.Empty<int>());
        var result = await service.GetContextAsync(42);
        Assert.Contains(result.Value!.EligibleWidgets, w => w.Key == "my-work" && w.IsRecommended);
        Assert.Contains(result.Value.DefaultLayout.Widgets, w => w.Key == "my-work" && w.Visible);
        Assert.Contains(result.Value.DefaultLayout.Widgets, w => w.Key == "support-queue" && w.Visible);
    }

    [Fact]
    public async Task AdministrationNameAndCtoPositionDoNotGrantTaskOrTeamAccess()
    {
        var repository = new FakeDashboardRepository("ADMINISTRATION") { TaskRead = false, Manager = false, Position = "cto" };
        var result = await CreateService("ADMINISTRATION", new[] { 7 }, repository).GetContextAsync(42);
        Assert.DoesNotContain(result.Value!.EligibleWidgets, w => w.Key is "my-work" or "team-capacity" or "development-flow");
    }

    [Theory]
    [InlineData(999)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ForeignDepartmentIdNeverReadsStatsOrSavesLayout(int id)
    {
        var repository = new FakeDashboardRepository("IT");
        var service = CreateService("IT", Array.Empty<int>(), repository);
        Assert.False((await service.GetContextAsync(42, departmentId: id)).Succeeded);
        Assert.False((await service.GetStatsAsync(42, query: new() { DepartmentId = id })).Succeeded);
        Assert.False((await service.SaveLayoutAsync(42, new() { DepartmentId = id, Layout = new() })).Succeeded);
        Assert.Equal(0, repository.DataReads);
        Assert.Null(repository.SavedLayout);
    }

    [Fact]
    public async Task FreshProductRevokeBlocksEvenWhenOuterProductAccessCacheAllows()
    {
        var repository = new FakeDashboardRepository("IT") { ProductAccessible = false };
        var service = CreateService("IT", Array.Empty<int>(), repository);
        Assert.False((await service.GetStatsAsync(42)).Succeeded);
        Assert.False((await service.GetContextAsync(42)).Succeeded);
        Assert.Equal(0, repository.DataReads);
    }

    [Fact]
    public async Task TemporarilyRevokedPreferencesSurviveSaveButNeverReturnToUnauthorizedClient()
    {
        var repository = new FakeDashboardRepository("IT")
        {
            StoredLayout = new() { Widgets = { new() { Key = "development-flow", Visible = true, X = 2, Y = 9, W = 6, H = 4 } } }
        };
        var result = await CreateService("IT", Array.Empty<int>(), repository).SaveLayoutAsync(
            42,
            new() { Layout = new() { Widgets = { new() { Key = "quick-actions", Visible = true } } } });
        Assert.True(result.Succeeded);
        Assert.Contains(repository.SavedLayout!.Widgets, w => w.Key == "development-flow" && w.X == 2 && w.H == 4);
        Assert.DoesNotContain(result.Value!.Widgets, w => w.Key == "development-flow");
    }

    [Fact]
    public async Task MultiTabVersionConflictDoesNotOverwriteStoredLayout()
    {
        var repository = new FakeDashboardRepository("IT") { Conflict = true };
        var result = await CreateService("IT", Array.Empty<int>(), repository).SaveLayoutAsync(42, new() { Layout = new() });
        Assert.Equal(OperationErrorType.Conflict, result.ErrorType);
        Assert.Null(repository.SavedLayout);
    }

    [Theory]
    [InlineData(48, 48)]
    [InlineData(64, 64)]
    [InlineData(17, 64)]
    public async Task LayoutDensityRoundTripsWithoutChangingAuthorization(int requested, int expected)
    {
        var repository = new FakeDashboardRepository("IT");
        var result = await CreateService("IT", Array.Empty<int>(), repository).SaveLayoutAsync(42, new()
        {
            DepartmentCategoryCode = "IT",
            Layout = new() { Version = 0, RowHeight = requested, Widgets = { new() { Key = "quick-actions", Visible = true, W = 12, H = 1 } } }
        });
        Assert.True(result.Succeeded);
        Assert.Equal(expected, result.Value!.RowHeight);
        Assert.Equal(expected, repository.SavedLayout!.RowHeight);
        Assert.DoesNotContain(result.Value.Widgets, item => item.Key == "development-flow");
    }

    [Fact]
    public async Task LegacyStoredLayoutKeepsItsRowHeightAndCoordinates()
    {
        var stored = JsonSerializer.Deserialize<DashboardLayoutDto>("{\"Version\":5,\"Widgets\":[{\"Key\":\"quick-actions\",\"Visible\":true,\"X\":3,\"Y\":9,\"W\":6,\"H\":4}]}")!;
        var repository = new FakeDashboardRepository("IT") { StoredLayout = stored };
        var context = await CreateService("IT", Array.Empty<int>(), repository).GetContextAsync(42);
        Assert.Equal(64, context.Value!.Layout.RowHeight);
        Assert.Equal(48, context.Value.DefaultLayout.RowHeight);
        Assert.Contains(context.Value.Layout.Widgets, item => item.Key == "quick-actions" && item.X == 3 && item.Y == 9 && item.W == 6 && item.H == 4);
        Assert.Equal(5, context.Value.Layout.Version);
    }

    [Fact]
    public async Task InheritedLayoutKeepsGeometryAndDoesNotInjectNewRecommendations()
    {
        var repository = new FakeDashboardRepository("OTHER")
        {
            StoredLayout = new()
            {
                IsInherited = true,
                Version = 0,
                RowHeight = 64,
                Widgets = { new() { Key = "quick-actions", Visible = true, X = 3, Y = 14, W = 6, H = 4 } }
            }
        };
        var context = await CreateService("OTHER", Array.Empty<int>(), repository).GetContextAsync(42);
        Assert.True(context.Succeeded);
        Assert.True(context.Value!.Layout.IsInherited);
        var widget = Assert.Single(context.Value.Layout.Widgets);
        Assert.Equal("quick-actions", widget.Key);
        Assert.Equal(14, widget.Y);
        Assert.Equal(64, context.Value.Layout.RowHeight);
        Assert.Contains(context.Value.EligibleWidgets, w => w.Key == "my-work" && w.IsRecommended);
    }

    [Fact]
    public async Task TaskRevokeRemovesSavedTaskWidgetsFromContextAndClientCannotReenableThem()
    {
        var repository = new FakeDashboardRepository("OTHER")
        {
            TaskRead = false,
            Manager = false,
            StoredLayout = new()
            {
                Widgets = { new() { Key = "my-work", Visible = true }, new() { Key = "active-sprint", Visible = true } }
            }
        };
        var service = CreateService("OTHER", Array.Empty<int>(), repository);
        var context = await service.GetContextAsync(42);
        Assert.DoesNotContain(context.Value!.EligibleWidgets, w => w.Key is "my-work" or "active-sprint");
        Assert.Empty(context.Value.Layout.Widgets);
        var saved = await service.SaveLayoutAsync(42, new() { Layout = new() { Widgets = { new() { Key = "my-work", Visible = true } } } });
        Assert.True(saved.Succeeded);
        Assert.Empty(saved.Value!.Widgets);
    }

    [Fact]
    public async Task TodayAgendaIsOptInAndRequiresTaskAccess()
    {
        var allowed = await CreateService("OTHER", Array.Empty<int>(), new FakeDashboardRepository("OTHER")).GetContextAsync(42);
        var widget = Assert.Single(allowed.Value!.EligibleWidgets, w => w.Key == "today-agenda");
        Assert.False(widget.IsRecommended);
        Assert.Contains(allowed.Value.DefaultLayout.Widgets, w => w.Key == "today-agenda" && !w.Visible);

        var denied = await CreateService("OTHER", Array.Empty<int>(), new FakeDashboardRepository("OTHER") { TaskRead = false, Manager = false }).GetContextAsync(42);
        Assert.DoesNotContain(denied.Value!.EligibleWidgets, w => w.Key == "today-agenda");
    }

    [Fact]
    public async Task ExplicitResetPersistsDefaultsSoAnotherDepartmentLayoutCannotReappear()
    {
        var repository = new FakeDashboardRepository("OTHER") { StoredLayout = new() { IsInherited = true, Version = 0 } };
        var result = await CreateService("OTHER", Array.Empty<int>(), repository).ResetLayoutAsync(42);
        Assert.True(result.Succeeded);
        Assert.NotNull(repository.SavedLayout);
        Assert.False(repository.SavedLayout!.IsInherited);
        Assert.Contains(repository.SavedLayout.Widgets, w => w.Key == "my-work" && w.Visible);
        repository.Conflict = true;
        Assert.Equal(OperationErrorType.Conflict, (await CreateService("OTHER", Array.Empty<int>(), repository).ResetLayoutAsync(42)).ErrorType);
    }

    [Fact]
    public async Task TeamWeeklyRequiresTeamCapabilityAndIsFullWidthByDefault()
    {
        var manager = await CreateService("OTHER", Array.Empty<int>(), new FakeDashboardRepository("OTHER")).GetContextAsync(42);
        Assert.Contains(manager.Value!.EligibleWidgets, w => w.Key == "team-weekly");
        Assert.Contains(manager.Value.DefaultLayout.Widgets, w => w.Key == "team-weekly" && w.W == 12);

        var member = await CreateService("OTHER", Array.Empty<int>(), new FakeDashboardRepository("OTHER") { Manager = false }).GetContextAsync(42);
        Assert.DoesNotContain(member.Value!.EligibleWidgets, w => w.Key == "team-weekly");
        Assert.DoesNotContain(member.Value.Layout.Widgets, w => w.Key == "team-weekly" && w.Visible);
    }

    [Fact]
    public async Task DepartmentManagerSeesWeeklyStatisticsWithoutTeamAccess()
    {
        var lead = await CreateService(
            "OTHER",
            Array.Empty<int>(),
            new FakeDashboardRepository("OTHER") { Manager = false, ManagedDepartments = new[] { 12 } }).GetContextAsync(42);
        Assert.Contains(lead.Value!.EligibleWidgets, w => w.Key == "team-weekly");
        Assert.Contains("dashboard.department.lead", lead.Value.Permissions);
        Assert.Contains("dashboard.team.weekly.view", lead.Value.Permissions);
        Assert.DoesNotContain("dashboard.team.view", lead.Value.Permissions);
    }

    [Theory]
    [InlineData("week", true)]
    [InlineData("lastweek", true)]
    [InlineData("last30", true)]
    [InlineData("nextweek", false)]
    public async Task DashboardPeriodAcceptsCurrentAndPreviousWeek(string period, bool valid)
    {
        var repository = new FakeDashboardRepository("IT");
        var result = await CreateService("IT", Array.Empty<int>(), repository).GetStatsAsync(42, query: new() { Period = period });
        Assert.Equal(valid, result.Succeeded);
        Assert.Equal(valid ? 1 : 0, repository.DataReads);
    }

    private static DashboardService CreateService(
        string departmentCategory,
        IReadOnlyCollection<int> authorizedGitLabConfigIds,
        FakeDashboardRepository? repository = null)
    {
        return new DashboardService(
            new FakeCurrentUserService(),
            new FakeProductAccessService(),
            repository ?? new FakeDashboardRepository(departmentCategory),
            new FakeGitLabPermissionService(authorizedGitLabConfigIds));
    }

    private sealed class FakeCurrentUserService : ICurrentUserService
    {
        public int UserId => 1001;
        public bool IsAuthenticated => true;
    }

    private sealed class FakeProductAccessService : IProductAccessService
    {
        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class FakeDashboardRepository : IDashboardRepository
    {
        private readonly string _departmentCategory;

        public FakeDashboardRepository(string departmentCategory)
        {
            _departmentCategory = departmentCategory;
        }

        public bool TaskRead { get; set; } = true;
        public bool Manager { get; set; } = true;
        public bool ProductAccessible { get; set; } = true;
        public string Position { get; set; } = "member";
        public bool Conflict { get; set; }
        public int[] ManagedDepartments { get; set; } = Array.Empty<int>();
        public int DataReads { get; private set; }

        public Task<DashboardAccessSnapshot> GetAccessSnapshotAsync(int productId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(new DashboardAccessSnapshot
            {
                ProductAccessible = ProductAccessible,
                TaskRead = TaskRead,
                TeamRead = Manager,
                Position = Position,
                ManagedDepartmentIds = ManagedDepartments,
                Departments = new[] { new DashboardDepartmentContextDto { Id = 12, Name = "Renamed department", CategoryCode = _departmentCategory, IsPrimary = true } }
            });

        public Task<DashboardStatsDto> GetScopedStatsAsync(
            int productId,
            int userId,
            DashboardQuery query,
            DashboardAccessSnapshot access,
            CancellationToken cancellationToken = default)
        {
            DataReads++;
            return Task.FromResult(new DashboardStatsDto { Capabilities = access.Capabilities });
        }

        public DashboardLayoutDto? StoredLayout { get; set; }
        public DashboardLayoutDto? SavedLayout { get; private set; }

        public Task<DashboardLayoutDto?> GetUserLayoutAsync(int productId, int userId, string categoryCode, CancellationToken cancellationToken = default)
            => Task.FromResult(StoredLayout);

        public Task SaveUserLayoutAsync(int productId, int userId, string categoryCode, DashboardLayoutDto layout, CancellationToken cancellationToken = default)
        {
            if (Conflict)
                throw new DashboardLayoutConflictException();
            SavedLayout = layout;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGitLabPermissionService : IGitLabPermissionService
    {
        private readonly IReadOnlyCollection<int> _authorizedConfigIds;

        public FakeGitLabPermissionService(IReadOnlyCollection<int> authorizedConfigIds)
        {
            _authorizedConfigIds = authorizedConfigIds;
        }

        public IReadOnlyCollection<GitLabPermissionDefinitionDto> GetCatalog() => Array.Empty<GitLabPermissionDefinitionDto>();

        public Task<OperationResult<GitLabPermissionSetDto>> GetPermissionSetAsync(int productId, int userId, int? configId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult<GitLabPermissionSetDto>.Validation("Not implemented in test."));

        public Task<OperationResult<GitLabPermissionSetDto>> UpdatePermissionSetAsync(UpdateGitLabPermissionsRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult<GitLabPermissionSetDto>.Validation("Not implemented in test."));

        public Task<OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>> GetCurrentUserEffectivePermissionsAsync(
            int productId,
            int? configId = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>.Success(Array.Empty<GitLabEffectivePermissionDto>()));

        public Task<OperationResult<IReadOnlyCollection<int>>> GetAuthorizedConfigIdsAsync(int productId, string permission, CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult<IReadOnlyCollection<int>>.Success(_authorizedConfigIds));

        public Task<OperationResult> AuthorizeAsync(int productId, int? configId, string permission, CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult.Success());
    }
}
