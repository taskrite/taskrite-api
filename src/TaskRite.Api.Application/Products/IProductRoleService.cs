using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public interface IProductRoleService
{
    Task<OperationResult<ProductRoleListResponseDto>> GetRolesAsync(CancellationToken cancellationToken = default);
}
