using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

/// <summary>Departments of a product and their categories. Members: <see cref="DepartmentMemberService"/>.</summary>
public sealed class DepartmentService : IDepartmentService
{
    private const string DepartmentNotFoundMessage = "Department not found";
    private const string CategoryNotFoundMessage = "Department category not found";

    private readonly ICurrentUserService _currentUser;
    private readonly DepartmentAccessGuard _guard;
    private readonly IDepartmentRepository _repository;
    private readonly IDepartmentCategoryRepository _categories;
    private readonly IDepartmentMemberRepository _members;
    private readonly IAuditLogService _auditLogService;
    private readonly IBillingService _billingService;

    public DepartmentService(
        ICurrentUserService currentUser,
        DepartmentAccessGuard guard,
        IDepartmentRepository repository,
        IDepartmentCategoryRepository categories,
        IDepartmentMemberRepository members,
        IAuditLogService auditLogService,
        IBillingService billingService)
    {
        _currentUser = currentUser;
        _guard = guard;
        _repository = repository;
        _categories = categories;
        _members = members;
        _auditLogService = auditLogService;
        _billingService = billingService;
    }

    public async Task<OperationResult<DepartmentListResult>> ListAsync(
        int productId,
        int? page = null,
        int? pageSize = null,
        string? search = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        var access = await _guard.ValidateProductAccessOrManagerAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return OperationResult<DepartmentListResult>.Forbidden(access.Message);

        var usePagination = page.HasValue || pageSize.HasValue;
        var normalizedPage = Math.Max(1, page ?? 1);
        var normalizedPageSize = usePagination ? Math.Clamp(pageSize ?? 20, 1, 100) : 0;
        var normalizedStatus = string.Equals(status, "active", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "inactive", StringComparison.OrdinalIgnoreCase)
            ? status?.ToLowerInvariant()
            : null;

        var result = await _repository.ListAsync(
            productId,
            normalizedPage,
            normalizedPageSize,
            usePagination,
            string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            normalizedStatus,
            cancellationToken);

        result.Page = normalizedPage;
        result.PageSize = usePagination ? normalizedPageSize : result.Total;
        return OperationResult<DepartmentListResult>.Success(result);
    }

    public async Task<OperationResult<DepartmentDetailDto>> GetDetailAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        var access = await _guard.ValidateProductAccessOrManagerAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return OperationResult<DepartmentDetailDto>.Forbidden(access.Message);
        if (!await _repository.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult<DepartmentDetailDto>.NotFound(DepartmentNotFoundMessage);

        var detail = await _repository.GetDetailAsync(productId, departmentId, cancellationToken);
        if (detail == null)
            return OperationResult<DepartmentDetailDto>.NotFound(DepartmentNotFoundMessage);
        detail.users = (await _members.GetUsersAsync(departmentId, cancellationToken)).ToList();
        return OperationResult<DepartmentDetailDto>.Success(detail);
    }

    public async Task<OperationResult<IReadOnlyCollection<DepartmentCategoryDto>>> GetCategoriesAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await _guard.ValidateProductAccessOrManagerAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return OperationResult<IReadOnlyCollection<DepartmentCategoryDto>>.Forbidden(access.Message);
        return OperationResult<IReadOnlyCollection<DepartmentCategoryDto>>.Success(await _categories.GetCategoriesAsync(productId, cancellationToken));
    }

    public async Task<OperationResult<DepartmentCategoryDto>> CreateCategoryAsync(int productId, DepartmentCategoryRequest request, CancellationToken cancellationToken = default)
    {
        var manager = await _guard.ValidateProductManagerAsync(productId, "Only the product manager can create categories", cancellationToken);
        if (!manager.Succeeded)
            return OperationResult<DepartmentCategoryDto>.Forbidden(manager.Message);
        if (request == null || string.IsNullOrWhiteSpace(request.Name))
            return OperationResult<DepartmentCategoryDto>.Validation("Category name is required");
        if (!await _repository.ProductExistsAsync(productId, cancellationToken))
            return OperationResult<DepartmentCategoryDto>.Validation("Product not found");

        int id;
        try
        {
            id = await _categories.CreateCategoryAsync(productId, _currentUser.UserId, request, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<DepartmentCategoryDto>.Forbidden("Product management access denied.");
        }
        catch (DepartmentCategoryUnavailableException)
        {
            return OperationResult<DepartmentCategoryDto>.Validation("Category unavailable");
        }
        var categories = await _categories.GetCategoriesAsync(productId, cancellationToken);
        var category = categories.FirstOrDefault(item => item.id == id);
        return category == null
            ? OperationResult<DepartmentCategoryDto>.NotFound("Category not found")
            : OperationResult<DepartmentCategoryDto>.Success(category);
    }

    public async Task<OperationResult<DepartmentCreatedResult>> CreateAsync(int productId, DepartmentRequest request, CancellationToken cancellationToken = default)
    {
        var validation = ValidateDepartmentRequest(request);
        if (!validation.Succeeded)
            return OperationResult<DepartmentCreatedResult>.Validation(validation.Message!);
        var manager = await _guard.ValidateProductManagerAsync(productId, "Only the product manager can create departments", cancellationToken);
        if (!manager.Succeeded)
            return OperationResult<DepartmentCreatedResult>.Forbidden(manager.Message);
        if (!await _repository.ProductExistsAsync(productId, cancellationToken))
            return OperationResult<DepartmentCreatedResult>.Validation("Product not found");
        if (!await CanUseCategoryAsync(productId, request.CategoryId, cancellationToken))
            return OperationResult<DepartmentCreatedResult>.Validation(CategoryNotFoundMessage);

        var departmentLimit = await _billingService.CheckProductAccountLimitAsync(productId, "MaxDepartments", cancellationToken);
        if (!departmentLimit.IsAllowed)
        {
            return OperationResult<DepartmentCreatedResult>.Forbidden(departmentLimit.Message ?? $"Department limit reached. Usage: {departmentLimit.UsedValue}/{departmentLimit.LimitValue}.");
        }

        int id;
        try
        {
            id = await _repository.CreateAsync(productId, _currentUser.UserId, request, cancellationToken);
        }
        catch (DepartmentCategoryUnavailableException)
        {
            return OperationResult<DepartmentCreatedResult>.Validation(CategoryNotFoundMessage);
        }
        catch (AccountQuotaExceededException ex)
        {
            return OperationResult<DepartmentCreatedResult>.Forbidden(ex.Message);
        }

        var created = new DepartmentCreatedResult
        {
            Id = id,
            ProductId = productId,
            Name = request.Name!.Trim(),
            Description = request.Description,
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            CategoryId = request.CategoryId,
            UserCount = 0
        };
        await _auditLogService.RecordAsync(DepartmentAuditEntries.Created(created), cancellationToken);
        return OperationResult<DepartmentCreatedResult>.Success(created);
    }

    public async Task<OperationResult> UpdateAsync(int productId, int departmentId, DepartmentRequest request, CancellationToken cancellationToken = default)
    {
        var validation = ValidateDepartmentRequest(request);
        if (!validation.Succeeded)
            return validation;
        var access = await _guard.ValidateProductAccessOrManagerAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access;
        var canUpdate = await _repository.IsProductManagerAsync(productId, _currentUser.UserId, cancellationToken)
            || await _repository.IsDepartmentManagerAsync(departmentId, _currentUser.UserId, cancellationToken);
        if (!canUpdate)
            return OperationResult.Forbidden("You do not have permission to update this department");
        if (!await _repository.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult.NotFound(DepartmentNotFoundMessage);
        if (!await CanUseCategoryAsync(productId, request.CategoryId, cancellationToken))
            return OperationResult.Validation(CategoryNotFoundMessage);

        var before = await _repository.GetAuditSnapshotAsync(productId, departmentId, cancellationToken);
        if (before == null)
            return OperationResult.NotFound(DepartmentNotFoundMessage);

        try
        {
            await _repository.UpdateAsync(departmentId, request, cancellationToken);
        }
        catch (DepartmentCategoryUnavailableException)
        {
            return OperationResult.Validation(CategoryNotFoundMessage);
        }

        var after = await _repository.GetAuditSnapshotAsync(productId, departmentId, cancellationToken);
        if (after != null)
        {
            foreach (var entry in DepartmentAuditEntries.Updated(before, after))
                await _auditLogService.RecordAsync(entry, cancellationToken);
        }
        return OperationResult.Success();
    }

    public async Task<OperationResult> DeleteAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        var manager = await _guard.ValidateProductManagerAsync(productId, "Only the product manager can delete departments", cancellationToken);
        if (!manager.Succeeded)
            return manager;
        if (!await _repository.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult.NotFound(DepartmentNotFoundMessage);

        var snapshot = await _repository.GetAuditSnapshotAsync(productId, departmentId, cancellationToken);
        await _repository.DeleteAsync(departmentId, cancellationToken);
        if (snapshot != null)
            await _auditLogService.RecordAsync(DepartmentAuditEntries.Deleted(snapshot), cancellationToken);
        return OperationResult.Success();
    }

    private async Task<bool> CanUseCategoryAsync(int productId, int? categoryId, CancellationToken cancellationToken)
        => !categoryId.HasValue || await _categories.DepartmentCategoryExistsAsync(productId, categoryId.Value, cancellationToken);

    private static OperationResult ValidateDepartmentRequest(DepartmentRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Name))
        {
            return OperationResult.Validation("Department name is required");
        }

        if (!string.IsNullOrWhiteSpace(request.Email) && !request.Email.Contains('@'))
        {
            return OperationResult.Validation("Enter a valid department email address");
        }

        return OperationResult.Success();
    }
}
