using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.UserManagement.Models;

namespace TaskRite.Api.Application.UserManagement;

public interface IUserManagementService
{
    Task<OperationResult<bool>> GetAccessAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<UserManagementListResponseDto>> GetUsersAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<CreateUserManagementResponseDto>> CreateUserAsync(CreateUserManagementRequestDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<UpdateUserManagementResponseDto>> UpdateUserAsync(int id, UpdateUserManagementRequestDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<UserManagementSuccessResponseDto>> ResetPasswordAsync(int id, CancellationToken cancellationToken = default);
}


