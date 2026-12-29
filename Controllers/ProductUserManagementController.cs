using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.ProductUserManagement.Models;
using TaskRite.Api.Hubs;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class ProductUserManagementController : ControllerBase
{
    private readonly IProductUserManagementService _productUserManagementService;
    private readonly IGitLabPermissionService _gitLabPermissionService;

    public ProductUserManagementController(IProductUserManagementService productUserManagementService, IGitLabPermissionService gitLabPermissionService)
    {
        _productUserManagementService = productUserManagementService;
        _gitLabPermissionService = gitLabPermissionService;
    }


    // GET: api/ProductUserManagement/{productId}/users/{userId}/permissions
    [HttpGet("{productId:int}/users/{userId:int}/permissions")]
    public async Task<IActionResult> GetProductUserPermissions(int productId, int userId, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productUserManagementService.GetProductUserPermissionsAsync(productId, userId, cancellationToken);
            return this.ToActionResult(result, unauthorizedMessage: "Invalid token.", errorShape: ApiErrorResponseShape.Error, forbidWithoutBody: true, notFoundMessage: "Resource not found.", validationMessage: "Invalid request data.", serverErrorMessage: "An error occurred while fetching product user permissions.");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "An error occurred while fetching product user permissions."
            });
        }
    }

    // PUT: api/ProductUserManagement/{productId}/users/{userId}/permissions
    [HttpPut("{productId:int}/users/{userId:int}/permissions")]
    public async Task<IActionResult> UpdateProductUserPermissions(int productId, int userId, [FromBody] UpdateProductUserPermissionsRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            request ??= new UpdateProductUserPermissionsRequest();
            request.ProductId = productId;
            request.UserId = userId;

            var result = await _productUserManagementService.UpdateProductUserPermissionsAsync(request, cancellationToken);
            if (result.Succeeded)
                await DashboardAccessNotifications.PublishAsync(HttpContext, request.ProductId, request.UserId);
            return this.ToActionResult(result, unauthorizedMessage: "Invalid token.", errorShape: ApiErrorResponseShape.Error, forbidWithoutBody: true, notFoundMessage: "Resource not found.", validationMessage: "Invalid request data.", serverErrorMessage: "An error occurred while updating product user permissions.");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "An error occurred while updating product user permissions."
            });
        }
    }

    [HttpGet("{productId:int}/users/{userId:int}/gitlab-permissions")]
    public async Task<IActionResult> GetGitLabPermissions(int productId, int userId, [FromQuery] int? configId = null, CancellationToken cancellationToken = default)
    {
        var result = await _gitLabPermissionService.GetPermissionSetAsync(productId, userId, configId, cancellationToken);
        return this.ToActionResult(result, unauthorizedMessage: "Invalid token.", errorShape: ApiErrorResponseShape.Error, forbidWithoutBody: true, notFoundMessage: "Resource not found.", validationMessage: "Invalid request data.", serverErrorMessage: "An error occurred while fetching GitLab permissions.");
    }

    [HttpPut("{productId:int}/users/{userId:int}/gitlab-permissions")]
    public async Task<IActionResult> UpdateGitLabPermissions(int productId, int userId, [FromQuery] int? configId, [FromBody] UpdateGitLabPermissionsRequest request, CancellationToken cancellationToken = default)
    {
        request ??= new UpdateGitLabPermissionsRequest();
        request.ProductId = productId;
        request.UserId = userId;
        request.ConfigId = configId;

        var result = await _gitLabPermissionService.UpdatePermissionSetAsync(request, cancellationToken);
        if (result.Succeeded)
            await DashboardAccessNotifications.PublishAsync(HttpContext, request.ProductId, request.UserId);
        return this.ToActionResult(result, unauthorizedMessage: "Invalid token.", errorShape: ApiErrorResponseShape.Error, forbidWithoutBody: true, notFoundMessage: "Resource not found.", validationMessage: "Invalid request data.", serverErrorMessage: "An error occurred while updating GitLab permissions.");
    }

    [HttpGet("gitlab-permissions/catalog")]
    public IActionResult GetGitLabPermissionCatalog()
    {
        return Ok(new { permissions = _gitLabPermissionService.GetCatalog() });
    }
    // PUT: api/ProductUserManagement
    [HttpPut]
    public async Task<IActionResult> UpdateProductUser([FromBody] UpdateProductUserRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productUserManagementService.UpdateProductUserAsync(request, cancellationToken);
            if (result.Succeeded)
                await DashboardAccessNotifications.PublishAsync(HttpContext, request.ProductId, request.UserId);
            return this.ToActionResult(result, unauthorizedMessage: "Invalid token.", errorShape: ApiErrorResponseShape.Error, forbidWithoutBody: true, notFoundMessage: "Resource not found.", validationMessage: "Invalid request data.", serverErrorMessage: "An error occurred while updating the user.");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "An error occurred while updating the user."
            });
        }
    }
}

