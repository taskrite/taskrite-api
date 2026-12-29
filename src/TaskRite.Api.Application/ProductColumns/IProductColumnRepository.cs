using TaskRite.Api.Application.ProductColumns.Models;

namespace TaskRite.Api.Application.ProductColumns;

public interface IProductColumnRepository
{
    Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<int> CountActiveAsync(int productId, CancellationToken cancellationToken = default);
    Task<(bool HasAccess, IReadOnlyCollection<ProductColumnDto> Columns)> ListForUserAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<ProductColumnDto?> GetAsync(int id, CancellationToken cancellationToken = default);
    Task<int?> GetProductIdAsync(int id, CancellationToken cancellationToken = default);
    Task<(int Id, ProductColumnDto? Column)> CreateAsync(CreateProductColumnRequest request, string normalizedStatus, int userId, CancellationToken cancellationToken = default);
    Task<ProductColumnDto?> UpdateAsync(int id, int productId, int userId, UpdateProductColumnRequest request, string normalizedStatus, CancellationToken cancellationToken = default);
    Task<ProductColumnDeleteOutcome> DeleteAsync(int id, int productId, int? destinationColumnId, int deletedByUserId, CancellationToken cancellationToken = default);
    Task<ProductColumnReorderResult?> ReorderAsync(ReorderColumnsRequest request, int userId, CancellationToken cancellationToken = default);
}



