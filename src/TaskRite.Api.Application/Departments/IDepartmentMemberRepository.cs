using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

public interface IDepartmentMemberRepository
{
    Task<DepartmentMemberAuditSnapshot?> GetDepartmentMemberSnapshotAsync(int departmentId, int userId, CancellationToken cancellationToken = default);
    Task<DepartmentMemberAuditSnapshot?> GetUserSnapshotAsync(int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<DepartmentUserDto>> GetUsersAsync(int departmentId, CancellationToken cancellationToken = default);
    Task<bool> UserExistsAsync(int userId, CancellationToken cancellationToken = default);
    Task<bool> ProductUserExistsAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> DepartmentMemberRecordExistsAsync(int departmentId, int userId, CancellationToken cancellationToken = default);
    Task<bool> DeletedDepartmentMemberExistsAsync(int departmentId, int userId, CancellationToken cancellationToken = default);
    Task<bool> ActiveDepartmentMemberExistsAsync(int departmentId, int userId, CancellationToken cancellationToken = default);
    Task ReactivateDepartmentMemberAsync(int productId, int departmentId, int userId, bool isPrimary, CancellationToken cancellationToken = default);
    Task AddDepartmentMemberAsync(int productId, int departmentId, int userId, string role, bool isPrimary, CancellationToken cancellationToken = default);
    Task SetPrimaryDepartmentAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default);
    Task SetDepartmentMemberRoleAsync(int departmentId, int userId, string role, CancellationToken cancellationToken = default);
    Task RemoveDepartmentMemberAsync(int departmentId, int userId, CancellationToken cancellationToken = default);
}
