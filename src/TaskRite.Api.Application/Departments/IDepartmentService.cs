using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

public interface IDepartmentService
{
    Task<OperationResult<DepartmentListResult>> ListAsync(int productId, int? page = null, int? pageSize = null, string? search = null, string? status = null, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<DepartmentCategoryDto>>> GetCategoriesAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<DepartmentCategoryDto>> CreateCategoryAsync(int productId, DepartmentCategoryRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<DepartmentDetailDto>> GetDetailAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<OperationResult<DepartmentCreatedResult>> CreateAsync(int productId, DepartmentRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateAsync(int productId, int departmentId, DepartmentRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
}
