using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

/// <summary>Product directory, product settings and the product team. Invitations: <see cref="ProductInvitationService"/>.</summary>
public sealed class ProductService : IProductService
{
    private const string InvalidTokenMessage = "Invalid token";
    private readonly ICurrentUserService _currentUser;
    private readonly IProductRepository _repository;
    private readonly IProductMemberRepository _members;
    private readonly IAuditLogService _auditLogService;
    private readonly IBillingService _billingService;
    private readonly IRealtimeMembershipRevoker _realtimeRevoker;
    private readonly bool _saas;

    public ProductService(ICurrentUserService currentUser, IProductRepository repository, IProductMemberRepository members, IAuditLogService auditLogService, IBillingService billingService, IConfiguration configuration, IRealtimeMembershipRevoker realtimeRevoker)
    {
        _currentUser = currentUser;
        _repository = repository;
        _members = members;
        _auditLogService = auditLogService;
        _billingService = billingService;
        _realtimeRevoker = realtimeRevoker;
        _saas = DeploymentSettings.IsSaaS(configuration);
    }

    public async Task<OperationResult<ProductListResponseDto>> GetProductsAsync(int page = 1, int pageSize = 20, string? search = null, string? status = null, CancellationToken cancellationToken = default, bool legacyInlineLogos = false, int? accountId = null)
    {
        var auth = ValidateAuthentication();
        if (!auth.Succeeded)
            return auth.ToFailure<ProductListResponseDto>();

        if (accountId is <= 0)
            return OperationResult<ProductListResponseDto>.Validation("Invalid workspace.");
        if (accountId.HasValue && !await _repository.HasAccountAccessAsync(accountId.Value, _currentUser.UserId, cancellationToken))
            return OperationResult<ProductListResponseDto>.Forbidden("Workspace access denied.");

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var result = await _repository.GetProductsAsync(_currentUser.UserId, page, pageSize, search, status, cancellationToken, legacyInlineLogos, accountId);
        return OperationResult<ProductListResponseDto>.Success(new ProductListResponseDto
        {
            products = result.Items.ToList(),
            total = result.Total,
            page = page,
            pageSize = pageSize
        });
    }

    public async Task<OperationResult<ProductUserRoleDto>> GetUserRoleAsync(int productId, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthentication();
        if (!auth.Succeeded)
            return auth.ToFailure<ProductUserRoleDto>();
        if (productId <= 0)
            return OperationResult<ProductUserRoleDto>.Validation("ProductId is required");

        var role = await _members.GetUserRoleAsync(productId, _currentUser.UserId, cancellationToken);
        return role == null
            ? OperationResult<ProductUserRoleDto>.NotFound("The user was not found in this product")
            : OperationResult<ProductUserRoleDto>.Success(role);
    }

    public async Task<OperationResult<TeamMembersResponseDto>> GetTeamAsync(int id, CancellationToken cancellationToken = default)
    {
        var access = await ValidateProductAccessOrManagerAsync(id, "You do not have access to this product", cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<TeamMembersResponseDto>();

        var members = await _members.GetTeamAsync(id, cancellationToken);
        return OperationResult<TeamMembersResponseDto>.Success(new TeamMembersResponseDto { members = members.ToList() });
    }

    public async Task<OperationResult<ProductUpdateResponseDto>> UpdateAsync(int id, ProductUpdateDto dto, CancellationToken cancellationToken = default)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.name))
            return OperationResult<ProductUpdateResponseDto>.Validation("Product name is required");

        var manager = await ValidateManagerAsync(id, "Only the product manager can do this", cancellationToken);
        if (!manager.Succeeded)
            return manager.ToFailure<ProductUpdateResponseDto>();

        var before = await _repository.GetProductAuditSnapshotAsync(id, cancellationToken);
        if (before == null)
            return OperationResult<ProductUpdateResponseDto>.NotFound("Product not found");

        ProductUpdateResponseDto result;
        try
        {
            result = await _repository.UpdateProductAsync(id, dto, cancellationToken);
        }
        catch (ProductManagerNotEligibleException error)
        {
            return OperationResult<ProductUpdateResponseDto>.Validation(error.Message);
        }
        catch (ProductNameValidationException error)
        {
            return OperationResult<ProductUpdateResponseDto>.Validation(error.Message);
        }
        catch (ArgumentException)
        {
            return OperationResult<ProductUpdateResponseDto>.Validation("Invalid product logo.");
        }
        var after = await _repository.GetProductAuditSnapshotAsync(id, cancellationToken);
        if (after != null)
            await RecordProductUpdateAuditAsync(before, after, cancellationToken);
        return OperationResult<ProductUpdateResponseDto>.Success(result);
    }

    public async Task<OperationResult<ProductDeleteResponseDto>> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var manager = await ValidateManagerAsync(id, "Only the product manager can do this", cancellationToken);
        if (!manager.Succeeded)
            return manager.ToFailure<ProductDeleteResponseDto>();

        var before = await _repository.GetProductAuditSnapshotAsync(id, cancellationToken);
        if (before == null)
            return OperationResult<ProductDeleteResponseDto>.NotFound("Product not found");
        var deleted = await _realtimeRevoker.RevokeDeletedProductAsync(id, () => _repository.DeleteProductAsync(id, cancellationToken), cancellationToken);
        if (!deleted)
            return OperationResult<ProductDeleteResponseDto>.NotFound("Product not found");
        await _auditLogService.RecordAsync(ProductAuditEntries.ProductDeleted(before), cancellationToken);
        return OperationResult<ProductDeleteResponseDto>.Success(new ProductDeleteResponseDto { message = "Product deleted successfully", productId = id });
    }

    public async Task<OperationResult<ProductCreatedResponseDto>> CreateAsync(ProductCreateDto dto, CancellationToken cancellationToken = default)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.name))
            return OperationResult<ProductCreatedResponseDto>.Validation("Product name is required");

        var auth = ValidateAuthentication();
        if (!auth.Succeeded)
            return auth.ToFailure<ProductCreatedResponseDto>();

        var accountId = await _billingService.GetCurrentAccountIdAsync(cancellationToken);
        if (_saas && !accountId.HasValue)
            return OperationResult<ProductCreatedResponseDto>.Conflict("Select an account before creating a product.");
        var productLimit = await _billingService.CheckCurrentAccountLimitAsync("MaxProducts", cancellationToken);
        if (!productLimit.IsAllowed)
            return OperationResult<ProductCreatedResponseDto>.Forbidden(productLimit.Message);

        var userId = _currentUser.UserId;
        ProductCreatedResponseDto created;
        try
        {
            created = await _repository.CreateProductAsync(dto, userId, accountId, cancellationToken);
        }
        catch (ProductNameValidationException error)
        {
            return OperationResult<ProductCreatedResponseDto>.Validation(error.Message);
        }
        catch (ArgumentException)
        {
            return OperationResult<ProductCreatedResponseDto>.Validation("Invalid product logo.");
        }
        catch (AccountQuotaExceededException error)
        {
            return OperationResult<ProductCreatedResponseDto>.Forbidden(error.Message);
        }
        catch (UnauthorizedAccessException error)
        {
            return OperationResult<ProductCreatedResponseDto>.Forbidden(error.Message);
        }

        var product = created.product;
        await _auditLogService.RecordAsync(ProductAuditEntries.ProductCreated(product.id, product.name, dto, userId), cancellationToken);
        var ownerName = await _members.GetUserDisplayNameAsync(userId, cancellationToken);
        await _auditLogService.RecordAsync(ProductAuditEntries.InitialOwnerAdded(product.id, product.name, userId, ownerName), cancellationToken);
        return OperationResult<ProductCreatedResponseDto>.Success(created);
    }

    public async Task<OperationResult<IReadOnlyCollection<ProductUserOptionDto>>> GetUsersAsync(int id, CancellationToken cancellationToken = default)
    {
        var access = await ValidateProductAccessOrManagerAsync(id, "You do not have access to this product", cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<ProductUserOptionDto>>();

        return OperationResult<IReadOnlyCollection<ProductUserOptionDto>>.Success(await _members.GetProductUsersAsync(id, cancellationToken));
    }

    public async Task<OperationResult<ProductSuccessResponseDto>> SoftDeleteTeamMemberAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        var manager = await ValidateManagerAsync(productId, "Only the product manager can remove team members", cancellationToken);
        if (!manager.Succeeded)
            return manager.ToFailure<ProductSuccessResponseDto>();

        if (!await _members.ActiveTeamMemberExistsAsync(productId, userId, cancellationToken))
            return OperationResult<ProductSuccessResponseDto>.NotFound("Team member not found");

        var removed = await _realtimeRevoker.RevokeProductAsync(productId, userId, () => _members.SoftDeleteTeamMemberAsync(productId, userId, cancellationToken), cancellationToken);
        if (!removed)
            return OperationResult<ProductSuccessResponseDto>.Validation("The operation failed");

        var displayName = await _members.GetUserDisplayNameAsync(userId, cancellationToken);
        await _auditLogService.RecordAsync(ProductAuditEntries.MemberRemoved(productId, userId, displayName), cancellationToken);
        return OperationResult<ProductSuccessResponseDto>.Success(new ProductSuccessResponseDto { Message = "Team member removed", Success = true });
    }

    /// <summary>Records one summary entry, then one entry of its own for each field that has a dedicated audit action.</summary>
    private async Task RecordProductUpdateAuditAsync(ProductAuditSnapshot before, ProductAuditSnapshot after, CancellationToken cancellationToken)
    {
        var updated = ProductAuditEntries.ProductUpdated(before, after);
        if (updated == null)
            return;
        await _auditLogService.RecordAsync(updated, cancellationToken);

        if (before.Name != after.Name)
            await _auditLogService.RecordAsync(ProductAuditEntries.NameChanged(before, after), cancellationToken);
        if (before.Description != after.Description)
            await _auditLogService.RecordAsync(ProductAuditEntries.DescriptionChanged(before, after), cancellationToken);
        if (before.ManagerUserId != after.ManagerUserId)
        {
            var managerName = await _members.GetUserDisplayNameAsync(after.ManagerUserId, cancellationToken);
            var previousManagerName = await _members.GetUserDisplayNameAsync(before.ManagerUserId, cancellationToken);
            await _auditLogService.RecordAsync(ProductAuditEntries.ManagerChanged(before, after, previousManagerName, managerName), cancellationToken);
        }
        if (before.Status != after.Status)
            await _auditLogService.RecordAsync(ProductAuditEntries.StatusChanged(before, after), cancellationToken);
    }

    private async Task<OperationResult> ValidateManagerAsync(int productId, string forbiddenMessage, CancellationToken cancellationToken)
    {
        var auth = ValidateAuthentication();
        if (!auth.Succeeded)
            return auth;

        return await _repository.IsProductManagerAsync(productId, _currentUser.UserId, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.Forbidden(forbiddenMessage);
    }

    private async Task<OperationResult> ValidateProductAccessOrManagerAsync(int productId, string forbiddenMessage, CancellationToken cancellationToken)
    {
        var auth = ValidateAuthentication();
        if (!auth.Succeeded)
            return auth;

        var hasAccess = await _repository.HasProductAccessAsync(productId, _currentUser.UserId, cancellationToken)
            || await _repository.IsProductManagerAsync(productId, _currentUser.UserId, cancellationToken);

        return hasAccess ? OperationResult.Success() : OperationResult.Forbidden(forbiddenMessage);
    }

    private OperationResult ValidateAuthentication() => _currentUser.IsAuthenticated ? OperationResult.Success() : OperationResult.Unauthorized(InvalidTokenMessage);
}
