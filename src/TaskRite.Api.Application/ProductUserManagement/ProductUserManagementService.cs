using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.ProductUserManagement.Models;

namespace TaskRite.Api.Application.ProductUserManagement;

public sealed class ProductUserManagementService : IProductUserManagementService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly IProductUserManagementRepository _repository;
    private readonly IAuditLogService _auditLogService;

    public ProductUserManagementService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        IProductUserManagementRepository repository,
        IAuditLogService auditLogService)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _auditLogService = auditLogService;
    }

    public async Task<OperationResult<UserUpdateResponseDto>> UpdateProductUserAsync(UpdateProductUserRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || request.UserId <= 0 || request.ProductId <= 0)
        {
            return OperationResult<UserUpdateResponseDto>.Validation("Invalid request data.");
        }

        if (!ProductRoles.TryNormalize(request.RoleName, out var roleName))
        {
            return OperationResult<UserUpdateResponseDto>.Validation("Invalid role.");
        }

        var access = await ValidateManagementAccessAsync(request.ProductId, cancellationToken);
        if (!access.Succeeded)
        {
            return access.ToFailure<UserUpdateResponseDto>();
        }

        var oldRole = await _repository.GetProductUserRoleAsync(request.ProductId, request.UserId, cancellationToken);
        var updated = await _repository.UpdateProductUserRoleAsync(request.ProductId, request.UserId, roleName, _currentUser.UserId, oldRole, cancellationToken);
        if (!updated)
        {
            return OperationResult<UserUpdateResponseDto>.Forbidden("Role assignment denied or membership changed.");
        }

        if (!string.Equals(oldRole, roleName, StringComparison.OrdinalIgnoreCase))
        {

            await _auditLogService.RecordAsync(new AuditLogEntryRequest
            {
                ProductId = request.ProductId,
                Action = AuditActions.ProductMemberRoleChanged,
                EntityType = AuditEntityTypes.ProductMember,
                EntityId = request.UserId.ToString(),
                TargetUserId = request.UserId,
                TargetDisplayNameSnapshot = await _repository.GetUserDisplayNameAsync(request.UserId, cancellationToken),
                Description = "Product member role changed.",
                OldValues = new Dictionary<string, object?> { ["role"] = oldRole },
                NewValues = new Dictionary<string, object?> { ["role"] = roleName },
                ChangedFields = new[] { "role" },
                Severity = AuditSeverities.Warning
            }, cancellationToken);
        }

        return OperationResult<UserUpdateResponseDto>.Success(new UserUpdateResponseDto
        {
            message = "User updated successfully.",
            userId = request.UserId,
            productId = request.ProductId
        });
    }

    public async Task<OperationResult<ProductUserPermissionsDto>> GetProductUserPermissionsAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        if (productId <= 0 || userId <= 0)
        {
            return OperationResult<ProductUserPermissionsDto>.Validation("Invalid request data.");
        }

        var access = await ValidatePermissionReadAccessAsync(productId, userId, cancellationToken);
        if (!access.Succeeded)
        {
            return access.ToFailure<ProductUserPermissionsDto>();
        }

        var permissions = await _repository.GetProductUserPermissionsAsync(productId, userId, cancellationToken);
        return permissions == null
            ? OperationResult<ProductUserPermissionsDto>.Forbidden("Permission assignment denied or membership changed.")
            : OperationResult<ProductUserPermissionsDto>.Success(permissions);
    }

    public async Task<OperationResult<ProductUserPermissionsDto>> UpdateProductUserPermissionsAsync(UpdateProductUserPermissionsRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || request.ProductId <= 0 || request.UserId <= 0)
        {
            return OperationResult<ProductUserPermissionsDto>.Validation("Invalid request data.");
        }

        var access = await ValidateManagementAccessAsync(request.ProductId, cancellationToken);
        if (!access.Succeeded)
        {
            return access.ToFailure<ProductUserPermissionsDto>();
        }

        var before = await _repository.GetProductUserPermissionsAsync(request.ProductId, request.UserId, cancellationToken);
        var updated = await _repository.UpsertProductUserPermissionsAsync(request, _currentUser.UserId, cancellationToken);
        if (!updated)
        {
            return OperationResult<ProductUserPermissionsDto>.Forbidden("Permission assignment denied or membership changed.");
        }

        var after = await _repository.GetProductUserPermissionsAsync(request.ProductId, request.UserId, cancellationToken)
            ?? new ProductUserPermissionsDto
            {
                ProductId = request.ProductId,
                UserId = request.UserId,
                CanDeleteTasks = request.CanDeleteTasks,
                CanManageSprints = request.CanManageSprints,
                CanEditOtherTasks = request.CanEditOtherTasks,
                CanAccessDeliveryControl = request.CanAccessDeliveryControl,
                CanAssignSupportTickets = request.CanAssignSupportTickets
            };

        var oldValues = PermissionValues(before);
        var newValues = PermissionValues(after);
        if (before == null || newValues.Any(permission => oldValues[permission.Key] != permission.Value))
        {
            await _auditLogService.RecordAsync(new AuditLogEntryRequest
            {
                ProductId = request.ProductId,
                Action = "ProductMemberPermissionChanged",
                EntityType = AuditEntityTypes.ProductMember,
                EntityId = request.UserId.ToString(),
                TargetUserId = request.UserId,
                TargetDisplayNameSnapshot = await _repository.GetUserDisplayNameAsync(request.UserId, cancellationToken),
                Description = "Product member permissions changed.",
                OldValues = oldValues.ToDictionary(permission => permission.Key, permission => (object?)permission.Value),
                NewValues = newValues.ToDictionary(permission => permission.Key, permission => (object?)permission.Value),
                ChangedFields = newValues.Keys.ToArray(),
                Severity = AuditSeverities.Warning
            }, cancellationToken);
        }

        return OperationResult<ProductUserPermissionsDto>.Success(after);
    }

    /// <summary>The permissions as audit values; a member without a permission record has none of them.</summary>
    private static Dictionary<string, bool> PermissionValues(ProductUserPermissionsDto? permissions) => new()
    {
        ["canDeleteTasks"] = permissions?.CanDeleteTasks ?? false,
        ["canManageSprints"] = permissions?.CanManageSprints ?? false,
        ["canEditOtherTasks"] = permissions?.CanEditOtherTasks ?? false,
        ["canAccessDeliveryControl"] = permissions?.CanAccessDeliveryControl ?? false,
        ["canAssignSupportTickets"] = permissions?.CanAssignSupportTickets ?? false
    };

    private async Task<OperationResult> ValidatePermissionReadAccessAsync(int productId, int userId, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
        {
            return OperationResult.Unauthorized("Invalid token.");
        }

        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult.Forbidden();
        }

        if (_currentUser.UserId == userId)
        {
            return OperationResult.Success();
        }

        if (!await _repository.CanManageProductUsersAsync(productId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult.Forbidden();
        }

        return OperationResult.Success();
    }

    private async Task<OperationResult> ValidateManagementAccessAsync(int productId, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
        {
            return OperationResult.Unauthorized("Invalid token.");
        }

        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult.Forbidden();
        }

        if (!await _repository.CanManageProductUsersAsync(productId, _currentUser.UserId, cancellationToken))
        {
            return OperationResult.Forbidden();
        }

        return OperationResult.Success();
    }
}
