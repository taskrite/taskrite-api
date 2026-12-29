using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.ProductUserManagement.Models;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class WorkspaceBootstrapControllerTests
{
    private const int UserId = 7;

    /// <summary>Interface fake: only the methods a test sets up answer; any other call fails the test.</summary>
    public class Fake<T> : DispatchProxy where T : class
    {
        public Dictionary<string, Func<object?[], object?>> Handlers { get; } = new();
        public List<string> Calls { get; } = new();

        public static (T Service, Fake<T> Fake) Create()
        {
            var service = Create<T, Fake<T>>();
            return (service, (Fake<T>)(object)service);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls.Add(targetMethod!.Name);
            return Handlers.TryGetValue(targetMethod.Name, out var handler)
                ? handler(args ?? [])
                : throw new InvalidOperationException($"Unexpected call {typeof(T).Name}.{targetMethod.Name}");
        }
    }

    private sealed class CurrentUser : ICurrentUserService
    {
        public int UserId => WorkspaceBootstrapControllerTests.UserId;
        public bool IsAuthenticated => true;
    }

    private sealed class Fixture
    {
        public readonly (IWorkspaceAccountRepository Service, Fake<IWorkspaceAccountRepository> Fake) Accounts = Fake<IWorkspaceAccountRepository>.Create();
        public readonly (IProductService Service, Fake<IProductService> Fake) Products = Fake<IProductService>.Create();
        public readonly (IProductRoleService Service, Fake<IProductRoleService> Fake) Roles = Fake<IProductRoleService>.Create();

        public readonly (ISupportTicketUserDepartmentService Service, Fake<ISupportTicketUserDepartmentService> Fake) Departments =
            Fake<ISupportTicketUserDepartmentService>.Create();

        public readonly (IProductUserManagementService Service, Fake<IProductUserManagementService> Fake) Permissions = Fake<IProductUserManagementService>.Create();
        public string DeploymentMode = "SaaS";
        public int ProductTotal = 2;

        public Fixture()
        {
            Accounts.Fake.Handlers["GetAsync"] = _ => Task.FromResult(new WorkspaceAccounts([new WorkspaceAccount(3, "Acme", "owner", true)], true));
            Products.Fake.Handlers["GetProductsAsync"] = args =>
            {
                var page = (int)args[0]!;
                var size = (int)args[1]!;
                var ids = Enumerable.Range((page - 1) * size + 1, Math.Max(0, Math.Min(size, ProductTotal - (page - 1) * size)));
                return Task.FromResult(OperationResult<ProductListResponseDto>.Success(new ProductListResponseDto
                {
                    products = ids.Select(id => new ProductSummaryDto { id = id, name = $"P{id}" }).ToList(),
                    total = ProductTotal,
                    page = page,
                    pageSize = size,
                }));
            };
            Products.Fake.Handlers["GetUserRoleAsync"] = args => Task.FromResult(OperationResult<ProductUserRoleDto>.Success(new ProductUserRoleDto
            {
                UserId = UserId,
                RoleId = 2,
                Role = "Developer"
            }));
            Roles.Fake.Handlers["GetRolesAsync"] = _ => Task.FromResult(OperationResult<ProductRoleListResponseDto>.Success(new ProductRoleListResponseDto()));
            Departments.Fake.Handlers["GetUserDepartmentAsync"] = _ =>
                Task.FromResult(OperationResult<SupportTicketUserDepartmentResult>.Success(new SupportTicketUserDepartmentResult
                {
                    DepartmentId = 4,
                    Department = "Support",
                    Role = "manager",
                    Found = true
                }));
            Permissions.Fake.Handlers["GetProductUserPermissionsAsync"] = args => Task.FromResult(OperationResult<ProductUserPermissionsDto>.Success(new ProductUserPermissionsDto
            {
                ProductId = (int)args[0]!,
                UserId = (int)args[1]!,
                CanDeleteTasks = true
            }));
        }

        public WorkspaceBootstrapController Controller()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Deployment:Mode"] = DeploymentMode }).Build();
            return new WorkspaceBootstrapController(new CurrentUser(), Accounts.Service, Products.Service, Roles.Service,
                Departments.Service, Permissions.Service, configuration)
            { ControllerContext = new() { HttpContext = Context() } };
        }

        public async Task<Dictionary<string, WorkspaceBootstrapController.BootstrapEntry>> Entries(int? productId)
        {
            var result = Assert.IsType<OkObjectResult>(await Controller().Get(productId, default));
            return Assert.IsType<WorkspaceBootstrapController.BootstrapResponse>(result.Value).Entries;
        }
    }

    private static DefaultHttpContext Context()
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], "fixture"));
        return context;
    }

    private static string Json(object? value) => JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static object? OkBody(IActionResult result) => Assert.IsType<OkObjectResult>(result).Value;

    [Fact]
    public async Task Each_entry_matches_the_body_of_its_own_endpoint()
    {
        var fixture = new Fixture();
        var entries = await fixture.Entries(productId: 2);
        var http = new ControllerContext { HttpContext = Context() };
        var productsController = new ProductsController(
            fixture.Products.Service,
            Fake<IProductInvitationService>.Create().Service,
            fixture.Roles.Service)
        { ControllerContext = http };
        var (gitLab, _) = Fake<IGitLabPermissionService>.Create();
        var permissionsController = new ProductUserManagementController(fixture.Permissions.Service, gitLab) { ControllerContext = http };

        Assert.Equal(Json(OkBody(await productsController.Get(1, 100))), Json(entries["/api/products?page=1&pageSize=100"].Body));
        Assert.Equal(Json(OkBody(await productsController.GetRoles(default))), Json(entries["/api/products/roles"].Body));
        Assert.Equal(Json(OkBody(await productsController.GetUserRole(2, default))), Json(entries["/api/products/user/role/2"].Body));
        Assert.Equal(
            Json(OkBody(await permissionsController.GetProductUserPermissions(2, UserId))),
            Json(entries[$"/api/ProductUserManagement/2/users/{UserId}/permissions"].Body));
        var department = Assert.IsType<UserDepartmentDto>(entries["/api/products/2/tickets/user-department"].Body);
        Assert.Equal((4, "Support", "manager", true), (department.departmentId, department.department, department.role, department.found));
        Assert.All(entries.Values, entry => Assert.Equal(200, entry.Status));
    }

    [Fact]
    public async Task Product_scoped_reads_need_a_product_the_user_can_see()
    {
        var fixture = new Fixture();
        foreach (var hint in new int?[] { null, 0, 999 })
        {
            var entries = await fixture.Entries(hint);
            Assert.DoesNotContain(entries.Keys, key => key.Contains("/user/role/") || key.Contains("user-department") || key.Contains("ProductUserManagement"));
        }
        Assert.DoesNotContain("GetUserRoleAsync", fixture.Products.Fake.Calls);
        Assert.Empty(fixture.Departments.Fake.Calls);
        Assert.Empty(fixture.Permissions.Fake.Calls);
    }

    [Fact]
    public async Task Failed_reads_are_left_out_so_the_client_reads_them_from_their_own_endpoint()
    {
        var fixture = new Fixture();
        fixture.Products.Fake.Handlers["GetUserRoleAsync"] = _ => Task.FromResult(OperationResult<ProductUserRoleDto>.Forbidden("no"));
        fixture.Roles.Fake.Handlers["GetRolesAsync"] = _ => Task.FromResult(OperationResult<ProductRoleListResponseDto>.Unexpected("db"));
        var entries = await fixture.Entries(productId: 1);
        Assert.False(entries.ContainsKey("/api/products/user/role/1"));
        Assert.False(entries.ContainsKey("/api/products/roles"));
        Assert.True(entries.ContainsKey("/api/products/1/tickets/user-department"));
    }

    [Fact]
    public async Task Every_product_page_is_included_up_to_the_page_limit()
    {
        var fixture = new Fixture { ProductTotal = 250 };
        var entries = await fixture.Entries(productId: 230);
        Assert.Equal(new[] { 1, 2, 3 }, entries.Keys.Where(key => key.StartsWith("/api/products?page=")).Select(key => int.Parse(key.Split('=')[1].Split('&')[0])).Order());
        Assert.True(entries.ContainsKey("/api/products/user/role/230"));

        var huge = new Fixture { ProductTotal = 100 * (WorkspaceBootstrapController.MaxProductPages + 5) };
        var hugeEntries = await huge.Entries(null);
        Assert.Equal(WorkspaceBootstrapController.MaxProductPages, hugeEntries.Keys.Count(key => key.StartsWith("/api/products?page=")));
    }

    [Fact]
    public async Task Accounts_are_read_only_in_saas_deployments()
    {
        var enterprise = new Fixture { DeploymentMode = "Enterprise" };
        Assert.False((await enterprise.Entries(null)).ContainsKey("/api/workspace-accounts"));
        Assert.Empty(enterprise.Accounts.Fake.Calls);
        Assert.True((await new Fixture().Entries(null)).ContainsKey("/api/workspace-accounts"));
    }

    [Fact]
    public async Task Response_is_never_cached()
    {
        var controller = new Fixture().Controller();
        await controller.Get(null, default);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
    }
}
