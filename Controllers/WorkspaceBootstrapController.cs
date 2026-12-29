using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.UserManagement.Models;

namespace TaskRite.Api.Controllers;

/// <summary>
/// One round trip for the reads the web app makes, one after another, before the first workspace screen:
/// workspace accounts, products, the role catalog and, for the product the browser last used,
/// the user's role, department and permissions. Each entry holds exactly the body its own endpoint returns,
/// keyed by that endpoint's path, so the client serves those reads from this response and keeps all of its
/// validation. Only successful reads are included; anything missing or failed is read from its own endpoint,
/// which keeps every error and authorization response exactly as it is today.
/// </summary>
[Authorize]
[ApiController]
[Route("api/workspace/bootstrap")]
public sealed class WorkspaceBootstrapController(
    ICurrentUserService user,
    IWorkspaceAccountRepository accounts,
    IProductService products,
    IProductRoleService roles,
    ISupportTicketUserDepartmentService departments,
    IProductUserManagementService permissions,
    IConfiguration configuration) : ControllerBase
{
    // Mirrors the web client's product read (page size 100) and bounds the work one request can trigger.
    public const int ProductPageSize = 100;
    public const int MaxProductPages = 20;

    public sealed class BootstrapEntry
    {
        public int Status { get; init; } = StatusCodes.Status200OK;
        public object? Body { get; init; }
    }

    public sealed class BootstrapResponse
    {
        public int Version { get; init; } = 1;
        public Dictionary<string, BootstrapEntry> Entries { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int? productId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        if (!user.IsAuthenticated || user.UserId <= 0)
            return Unauthorized();
        var userId = user.UserId;
        var entries = new Dictionary<string, BootstrapEntry>(StringComparer.OrdinalIgnoreCase);

        // Reads run one after another: the services share the request's scoped data access.
        if (DeploymentSettings.IsSaaS(configuration))
            entries["/api/workspace-accounts"] = Ok200(await accounts.GetAsync(userId, cancellationToken));

        var productIds = await AddProductPagesAsync(entries, cancellationToken);

        var roleCatalog = await roles.GetRolesAsync(cancellationToken);
        if (roleCatalog.Succeeded)
            entries["/api/products/roles"] = Ok200(roleCatalog.Value);

        // Product-scoped reads only for a product this user can see; the services still enforce access.
        if (productId is int id && id > 0 && productIds.Contains(id))
            await AddProductScopedReadsAsync(entries, id, userId, cancellationToken);

        return Ok(new BootstrapResponse { Entries = entries });
    }

    /// <summary>Adds every product page up to the page limit and returns the ids of the products on them.</summary>
    private async Task<HashSet<int>> AddProductPagesAsync(Dictionary<string, BootstrapEntry> entries, CancellationToken cancellationToken)
    {
        var productIds = new HashSet<int>();
        var lastPage = 1;
        for (var page = 1; page <= lastPage; page++)
        {
            var result = await products.GetProductsAsync(page, ProductPageSize, cancellationToken: cancellationToken);
            if (!result.Succeeded || result.Value is not { } body)
                break;
            // An empty first page is still the answer of its endpoint; a later empty page means the list shrank.
            if (page > 1 && body.products.Count == 0)
                break;
            if (page == 1)
                lastPage = Math.Min(MaxProductPages, (int)Math.Ceiling(body.total / (double)ProductPageSize));
            entries[ProductPageKey(page)] = Ok200(body);
            productIds.UnionWith(body.products.Select(product => product.id));
        }
        return productIds;
    }

    private async Task AddProductScopedReadsAsync(Dictionary<string, BootstrapEntry> entries, int productId, int userId, CancellationToken cancellationToken)
    {
        var role = await products.GetUserRoleAsync(productId, cancellationToken);
        if (role.Succeeded)
            entries[$"/api/products/user/role/{productId}"] = Ok200(role.Value);

        var department = await departments.GetUserDepartmentAsync(productId, cancellationToken);
        if (department.Succeeded && department.Value is { } found)
            entries[$"/api/products/{productId}/tickets/user-department"] = Ok200(new UserDepartmentDto
            {
                departmentId = found.DepartmentId,
                department = found.Department,
                role = found.Role,
                found = found.Found,
            });

        var userPermissions = await permissions.GetProductUserPermissionsAsync(productId, userId, cancellationToken);
        if (userPermissions.Succeeded)
            entries[$"/api/ProductUserManagement/{productId}/users/{userId}/permissions"] = Ok200(userPermissions.Value);
    }

    public static string ProductPageKey(int page) => $"/api/products?page={page}&pageSize={ProductPageSize}";

    private static BootstrapEntry Ok200(object? body) => new() { Body = body };
}
