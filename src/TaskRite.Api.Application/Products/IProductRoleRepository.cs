using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public interface IProductRoleRepository
{
    Task<IReadOnlyCollection<ProductRoleDto>> GetRolesAsync(CancellationToken cancellationToken = default);
}
