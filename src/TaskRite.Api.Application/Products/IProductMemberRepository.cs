using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public interface IProductMemberRepository
{
    Task<ProductUserRoleDto?> GetUserRoleAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<TeamMemberDto>> GetTeamAsync(int productId, CancellationToken cancellationToken = default);
    Task<string?> GetUserDisplayNameAsync(int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<ProductUserOptionDto>> GetProductUsersAsync(int productId, CancellationToken cancellationToken = default);
    Task<bool> ActiveTeamMemberExistsAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> SoftDeleteTeamMemberAsync(int productId, int userId, CancellationToken cancellationToken = default);
}
