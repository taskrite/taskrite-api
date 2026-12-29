using Microsoft.Extensions.Caching.Memory;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public sealed class ProductRoleService : IProductRoleService
{
    private const string RolesCacheKey = "product-roles:active";
    private static readonly TimeSpan RolesCacheDuration = TimeSpan.FromMinutes(5);

    private readonly IProductRoleRepository _repository;
    private readonly IMemoryCache _cache;

    public ProductRoleService(IProductRoleRepository repository, IMemoryCache cache)
    {
        _repository = repository;
        _cache = cache;
    }

    public async Task<OperationResult<ProductRoleListResponseDto>> GetRolesAsync(CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(RolesCacheKey, out IReadOnlyCollection<ProductRoleDto>? cachedRoles) && cachedRoles != null)
        {
            return OperationResult<ProductRoleListResponseDto>.Success(new ProductRoleListResponseDto
            {
                Roles = cachedRoles.ToList()
            });
        }

        var roles = await _repository.GetRolesAsync(cancellationToken);
        _cache.Set(RolesCacheKey, roles, RolesCacheDuration);

        return OperationResult<ProductRoleListResponseDto>.Success(new ProductRoleListResponseDto
        {
            Roles = roles.ToList()
        });
    }
}

