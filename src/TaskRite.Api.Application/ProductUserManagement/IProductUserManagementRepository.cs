using TaskRite.Api.Application.ProductUserManagement.Models;

namespace TaskRite.Api.Application.ProductUserManagement;

public interface IProductUserManagementRepository
{
    Task<bool> CanManageProductUsersAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<string?> GetProductUserRoleAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<string?> GetUserDisplayNameAsync(int userId, CancellationToken cancellationToken = default);
    Task<bool> UpdateProductUserRoleAsync(int productId, int userId, string roleName, int actorUserId, string? expectedRoleName, CancellationToken cancellationToken = default);
    Task<ProductUserPermissionsDto?> GetProductUserPermissionsAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> UpsertProductUserPermissionsAsync(UpdateProductUserPermissionsRequest request, int actorUserId, CancellationToken cancellationToken = default);
}
