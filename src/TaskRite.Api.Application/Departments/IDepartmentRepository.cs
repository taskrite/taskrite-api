using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

public interface IDepartmentRepository
{
    Task<bool> IsProductManagerAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> IsDepartmentManagerAsync(int departmentId, int userId, CancellationToken cancellationToken = default);
    Task<bool> ProductExistsAsync(int productId, CancellationToken cancellationToken = default);
    Task<bool> DepartmentExistsAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<DepartmentListResult> ListAsync(int productId, int page, int pageSize, bool usePagination, string? search = null, string? status = null, CancellationToken cancellationToken = default);
    Task<DepartmentDetailDto?> GetDetailAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<DepartmentAuditSnapshot?> GetAuditSnapshotAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<int> CreateAsync(int productId, int userId, DepartmentRequest request, CancellationToken cancellationToken = default);
    Task UpdateAsync(int departmentId, DepartmentRequest request, CancellationToken cancellationToken = default);
    Task DeleteAsync(int departmentId, CancellationToken cancellationToken = default);
}
