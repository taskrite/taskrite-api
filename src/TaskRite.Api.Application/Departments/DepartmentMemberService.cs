using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

/// <summary>Members of a department, their department role and their primary department.</summary>
public sealed class DepartmentMemberService : IDepartmentMemberService
{
    private const string DepartmentNotFoundMessage = "Department not found";

    private readonly DepartmentAccessGuard _guard;
    private readonly IDepartmentRepository _departments;
    private readonly IDepartmentMemberRepository _members;
    private readonly IAuditLogService _auditLogService;

    public DepartmentMemberService(
        DepartmentAccessGuard guard,
        IDepartmentRepository departments,
        IDepartmentMemberRepository members,
        IAuditLogService auditLogService)
    {
        _guard = guard;
        _departments = departments;
        _members = members;
        _auditLogService = auditLogService;
    }

    public async Task<OperationResult<IReadOnlyCollection<DepartmentUserDto>>> GetUsersAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        var access = await _guard.ValidateProductAccessOrManagerAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return OperationResult<IReadOnlyCollection<DepartmentUserDto>>.Forbidden(access.Message);
        if (!await _departments.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult<IReadOnlyCollection<DepartmentUserDto>>.NotFound(DepartmentNotFoundMessage);

        return OperationResult<IReadOnlyCollection<DepartmentUserDto>>.Success(await _members.GetUsersAsync(departmentId, cancellationToken));
    }

    public async Task<OperationResult> AddUserAsync(int productId, int departmentId, AddUserToDepartmentRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || request.UserId <= 0)
            return OperationResult.Validation("User ID is required");
        var manager = await _guard.ValidateProductManagerAsync(productId, "Only the product manager can add members", cancellationToken);
        if (!manager.Succeeded)
            return manager;
        if (!await _departments.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult.NotFound(DepartmentNotFoundMessage);
        if (!await _members.UserExistsAsync(request.UserId, cancellationToken))
            return OperationResult.Validation("User not found");
        if (!await _members.ProductUserExistsAsync(productId, request.UserId, cancellationToken))
            return OperationResult.Validation("The user does not belong to this product");
        var role = DepartmentMemberRoles.Normalize(request.Role);
        if (role is null)
            return OperationResult.Validation("Invalid department role");

        if (!await _members.DepartmentMemberRecordExistsAsync(departmentId, request.UserId, cancellationToken))
        {
            await _members.AddDepartmentMemberAsync(productId, departmentId, request.UserId, role, request.IsPrimary, cancellationToken);
            await RecordMemberAddedAsync(productId, departmentId, request.UserId, role, reactivated: false, cancellationToken);
            return OperationResult.Success("User added");
        }
        if (!await _members.DeletedDepartmentMemberExistsAsync(departmentId, request.UserId, cancellationToken))
            return OperationResult.Validation("The user is already in this department");

        await _members.ReactivateDepartmentMemberAsync(productId, departmentId, request.UserId, request.IsPrimary, cancellationToken);
        await _members.SetDepartmentMemberRoleAsync(departmentId, request.UserId, role, cancellationToken);
        await RecordMemberAddedAsync(productId, departmentId, request.UserId, role, reactivated: true, cancellationToken);
        return OperationResult.Success("User added to the department");
    }

    public async Task<OperationResult> SetPrimaryDepartmentAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        var manager = await _guard.ValidateProductManagerAsync(productId, "Only the product manager can assign a primary department", cancellationToken);
        if (!manager.Succeeded)
            return manager;
        if (!await _departments.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult.NotFound(DepartmentNotFoundMessage);
        if (!await _members.ProductUserExistsAsync(productId, userId, cancellationToken))
            return OperationResult.Validation("The user does not belong to this product");
        if (!await _members.ActiveDepartmentMemberExistsAsync(departmentId, userId, cancellationToken))
            return OperationResult.Validation("The user is not in this department");

        await _members.SetPrimaryDepartmentAsync(productId, departmentId, userId, cancellationToken);
        return OperationResult.Success();
    }

    public async Task<OperationResult> SetMemberRoleAsync(int productId, int departmentId, int userId, string? role, CancellationToken cancellationToken = default)
    {
        var newRole = string.IsNullOrWhiteSpace(role) ? null : DepartmentMemberRoles.Normalize(role);
        if (newRole is null)
            return OperationResult.Validation("Invalid department role");
        var manager = await _guard.ValidateProductManagerAsync(productId, "Only the product manager can assign a department manager", cancellationToken);
        if (!manager.Succeeded)
            return manager;
        if (!await _departments.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult.NotFound(DepartmentNotFoundMessage);
        if (!await _members.ActiveDepartmentMemberExistsAsync(departmentId, userId, cancellationToken))
            return OperationResult.NotFound("Department member not found");

        var department = await _departments.GetAuditSnapshotAsync(productId, departmentId, cancellationToken);
        var member = await _members.GetDepartmentMemberSnapshotAsync(departmentId, userId, cancellationToken);
        var previousRole = DepartmentMemberRoles.Normalize(member?.Role) ?? DepartmentMemberRoles.Member;
        if (previousRole == newRole)
            return OperationResult.Success();

        await _members.SetDepartmentMemberRoleAsync(departmentId, userId, newRole, cancellationToken);
        await _auditLogService.RecordAsync(DepartmentAuditEntries.MemberRoleChanged(productId, departmentId, userId, previousRole, newRole, department, member), cancellationToken);
        return OperationResult.Success();
    }

    public async Task<OperationResult> RemoveUserAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        var manager = await _guard.ValidateProductManagerAsync(productId, "Only the product manager can remove members", cancellationToken);
        if (!manager.Succeeded)
            return manager;
        if (!await _departments.DepartmentExistsAsync(productId, departmentId, cancellationToken))
            return OperationResult.NotFound(DepartmentNotFoundMessage);
        if (!await _members.ActiveDepartmentMemberExistsAsync(departmentId, userId, cancellationToken))
            return OperationResult.NotFound("Department member not found");

        var department = await _departments.GetAuditSnapshotAsync(productId, departmentId, cancellationToken);
        var member = await _members.GetDepartmentMemberSnapshotAsync(departmentId, userId, cancellationToken);
        await _members.RemoveDepartmentMemberAsync(departmentId, userId, cancellationToken);
        await _auditLogService.RecordAsync(DepartmentAuditEntries.MemberRemoved(productId, departmentId, userId, department, member), cancellationToken);
        return OperationResult.Success();
    }

    private async Task RecordMemberAddedAsync(int productId, int departmentId, int userId, string role, bool reactivated, CancellationToken cancellationToken)
    {
        var department = await _departments.GetAuditSnapshotAsync(productId, departmentId, cancellationToken);
        var member = await _members.GetDepartmentMemberSnapshotAsync(departmentId, userId, cancellationToken)
            ?? await _members.GetUserSnapshotAsync(userId, cancellationToken);
        await _auditLogService.RecordAsync(DepartmentAuditEntries.MemberAdded(productId, departmentId, userId, role, reactivated, department, member), cancellationToken);
    }
}
