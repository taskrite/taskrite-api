using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ProductColumns.Models;

namespace TaskRite.Api.Application.ProductColumns;

public interface IProductColumnService
{
    Task<OperationResult<IReadOnlyCollection<ProductColumnDto>>> ListAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductColumnDto>> GetAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductColumnCreateResponseDto>> CreateAsync(CreateProductColumnRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductColumnSuccessResponseDto>> UpdateAsync(int id, UpdateProductColumnRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductColumnSuccessResponseDto>> DeleteAsync(int id, DeleteProductColumnRequest? request = null, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductColumnSuccessResponseDto>> ReorderAsync(ReorderColumnsRequest request, CancellationToken cancellationToken = default);
}


