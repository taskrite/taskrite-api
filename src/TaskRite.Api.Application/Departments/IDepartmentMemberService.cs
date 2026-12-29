using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

public interface IDepartmentMemberService
{
    Task<OperationResult<IReadOnlyCollection<DepartmentUserDto>>> GetUsersAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<OperationResult> AddUserAsync(int productId, int departmentId, AddUserToDepartmentRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> SetPrimaryDepartmentAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default);
    Task<OperationResult> SetMemberRoleAsync(int productId, int departmentId, int userId, string? role, CancellationToken cancellationToken = default);
    Task<OperationResult> RemoveUserAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default);
}
