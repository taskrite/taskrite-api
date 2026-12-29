using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public interface IProductRepository
{
    Task<bool> HasAccountAccessAsync(int accountId, int userId, CancellationToken cancellationToken = default);
    Task<bool> IsProductManagerAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> ProductExistsAsync(int productId, CancellationToken cancellationToken = default);
    Task<ProductAuditSnapshot?> GetProductAuditSnapshotAsync(int productId, CancellationToken cancellationToken = default);
    Task<(IReadOnlyCollection<ProductSummaryDto> Items, int Total)> GetProductsAsync(int userId, int page, int pageSize, string? search = null, string? status = null, CancellationToken cancellationToken = default, bool legacyInlineLogos = false, int? accountId = null);
    Task<ProductUpdateResponseDto> UpdateProductAsync(int id, ProductUpdateDto dto, CancellationToken cancellationToken = default);
    /// <summary>Marks the product as deleted and keeps its data, so it can be restored. False when there is no such product.</summary>
    Task<bool> DeleteProductAsync(int id, CancellationToken cancellationToken = default);
    Task<ProductCreatedResponseDto> CreateProductAsync(ProductCreateDto dto, int userId, int? accountId = null, CancellationToken cancellationToken = default);
    Task<string?> GetProductNameAsync(int productId, CancellationToken cancellationToken = default);
}
