using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public interface IProductService
{
    Task<OperationResult<ProductListResponseDto>> GetProductsAsync(int page = 1, int pageSize = 20, string? search = null, string? status = null, CancellationToken cancellationToken = default, bool legacyInlineLogos = false, int? accountId = null);
    Task<OperationResult<ProductUserRoleDto>> GetUserRoleAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<TeamMembersResponseDto>> GetTeamAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductUpdateResponseDto>> UpdateAsync(int id, ProductUpdateDto dto, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductDeleteResponseDto>> DeleteAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductCreatedResponseDto>> CreateAsync(ProductCreateDto dto, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<ProductUserOptionDto>>> GetUsersAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductSuccessResponseDto>> SoftDeleteTeamMemberAsync(int productId, int userId, CancellationToken cancellationToken = default);
}
