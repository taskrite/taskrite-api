using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ProductUserManagement.Models;

namespace TaskRite.Api.Application.ProductUserManagement;

public interface IProductUserManagementService
{
    Task<OperationResult<UserUpdateResponseDto>> UpdateProductUserAsync(UpdateProductUserRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductUserPermissionsDto>> GetProductUserPermissionsAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductUserPermissionsDto>> UpdateProductUserPermissionsAsync(UpdateProductUserPermissionsRequest request, CancellationToken cancellationToken = default);
}
