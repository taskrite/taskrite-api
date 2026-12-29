using TaskRite.Api.Application.UserManagement.Models;

namespace TaskRite.Api.Application.UserManagement;

public interface IUserManagementRepository
{
    Task<bool> CanManageInstanceUsersAsync(int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<UserManagementListItemDto>> GetUsersAsync(int actorUserId, CancellationToken cancellationToken = default);
    Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken = default);
    Task<bool> EmailExistsAsync(string mail, int? exceptUserId = null, CancellationToken cancellationToken = default);
    Task<UserManagementListItemDto?> GetUserByIdAsync(int userId, int actorUserId, CancellationToken cancellationToken = default);
    Task<UserManagementListItemDto> CreateUserAsync(CreateUserManagementRequestDto request, string passwordHash, int actorUserId, CancellationToken cancellationToken = default);
    Task<bool> UpdateUserAsync(int id, UpdateUserManagementRequestDto request, int actorUserId, CancellationToken cancellationToken = default);
    Task<PasswordResetTarget?> GetPasswordResetTargetAsync(int id, int actorUserId, CancellationToken cancellationToken = default);
    Task<bool> UpdatePasswordAsync(int id, string passwordHash, int actorUserId, CancellationToken cancellationToken = default);
}

