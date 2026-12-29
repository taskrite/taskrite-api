using Microsoft.Extensions.Caching.Memory;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.ProductColumns.Models;

namespace TaskRite.Api.Application.ProductColumns;

public sealed class ProductColumnService : IProductColumnService
{
    public const int MaxColumnsPerProduct = 10;
    private const string InvalidStatusMessage = "Invalid column status. Supported values: todo, inprogress, review, done";
    private static readonly TimeSpan ListCacheDuration = TimeSpan.FromMinutes(2);

    private readonly ICurrentUserService _currentUser;
    private readonly IProductColumnRepository _repository;
    private readonly IProductColumnRealtimeNotifier _notifier;
    private readonly IMemoryCache _cache;

    public ProductColumnService(
        ICurrentUserService currentUser,
        IProductColumnRepository repository,
        IProductColumnRealtimeNotifier notifier,
        IMemoryCache cache)
    {
        _currentUser = currentUser;
        _repository = repository;
        _notifier = notifier;
        _cache = cache;
    }

    public async Task<OperationResult<IReadOnlyCollection<ProductColumnDto>>> ListAsync(int productId, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<IReadOnlyCollection<ProductColumnDto>>();

        // Cache data, never a positive authorization decision. Revoke applies on the next request.
        if (!await _repository.HasProductAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<IReadOnlyCollection<ProductColumnDto>>.Forbidden();

        var cacheKey = GetListCacheKey(productId, _currentUser.UserId);
        if (_cache.TryGetValue(cacheKey, out IReadOnlyCollection<ProductColumnDto>? cachedColumns) && cachedColumns != null)
        {
            return OperationResult<IReadOnlyCollection<ProductColumnDto>>.Success(cachedColumns);
        }

        var result = await _repository.ListForUserAsync(productId, _currentUser.UserId, cancellationToken);
        if (!result.HasAccess)
        {
            return OperationResult<IReadOnlyCollection<ProductColumnDto>>.Forbidden();
        }

        _cache.Set(cacheKey, result.Columns, ListCacheDuration);
        return OperationResult<IReadOnlyCollection<ProductColumnDto>>.Success(result.Columns);
    }

    public async Task<OperationResult<ProductColumnDto>> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<ProductColumnDto>();

        var column = await _repository.GetAsync(id, cancellationToken);
        if (column == null)
            return OperationResult<ProductColumnDto>.NotFound();
        if (!await _repository.HasProductAccessAsync(column.ProductId, _currentUser.UserId, cancellationToken))
            return OperationResult<ProductColumnDto>.Forbidden();

        return OperationResult<ProductColumnDto>.Success(column);
    }

    public async Task<OperationResult<ProductColumnCreateResponseDto>> CreateAsync(CreateProductColumnRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.ColumnLabel) || string.IsNullOrWhiteSpace(request.ColumnName))
        {
            return OperationResult<ProductColumnCreateResponseDto>.Validation("Column name and label are required");
        }

        if (!TryNormalizeColumnStatus(request.Status, out var normalizedStatus))
        {
            return OperationResult<ProductColumnCreateResponseDto>.Validation(InvalidStatusMessage);
        }

        var access = await ValidateProductAccessAsync(request.ProductId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<ProductColumnCreateResponseDto>();

        var activeColumnCount = await _repository.CountActiveAsync(request.ProductId, cancellationToken);
        if (activeColumnCount >= MaxColumnsPerProduct)
        {
            return OperationResult<ProductColumnCreateResponseDto>.Validation($"A product can have at most {MaxColumnsPerProduct} columns");
        }

        var created = await _repository.CreateAsync(request, normalizedStatus, _currentUser.UserId, cancellationToken);
        if (created.Id <= 0 || created.Column == null)
            return OperationResult<ProductColumnCreateResponseDto>.Forbidden();
        InvalidateListCache(request.ProductId);
        await _notifier.ProductColumnUpdatedAsync(created.Column, cancellationToken);

        return OperationResult<ProductColumnCreateResponseDto>.Success(new ProductColumnCreateResponseDto
        {
            Id = created.Id,
            ProductId = request.ProductId
        });
    }

    public async Task<OperationResult<ProductColumnSuccessResponseDto>> UpdateAsync(int id, UpdateProductColumnRequest request, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<ProductColumnSuccessResponseDto>();

        var productId = await _repository.GetProductIdAsync(id, cancellationToken);
        if (productId == null)
            return OperationResult<ProductColumnSuccessResponseDto>.NotFound();
        if (!await _repository.HasProductAccessAsync(productId.Value, _currentUser.UserId, cancellationToken))
            return OperationResult<ProductColumnSuccessResponseDto>.Forbidden();

        if (!TryNormalizeColumnStatus(request?.Status, out var normalizedStatus))
        {
            return OperationResult<ProductColumnSuccessResponseDto>.Validation(InvalidStatusMessage);
        }

        var updated = await _repository.UpdateAsync(id, productId.Value, _currentUser.UserId, request!, normalizedStatus, cancellationToken);
        if (updated == null)
            return OperationResult<ProductColumnSuccessResponseDto>.Forbidden();
        InvalidateListCache(productId.Value);
        await _notifier.ProductColumnUpdatedAsync(updated, cancellationToken);

        return OperationResult<ProductColumnSuccessResponseDto>.Success(new ProductColumnSuccessResponseDto
        {
            Message = "Column updated",
            Success = true
        });
    }

    public async Task<OperationResult<ProductColumnSuccessResponseDto>> DeleteAsync(int id, DeleteProductColumnRequest? request = null, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<ProductColumnSuccessResponseDto>();

        var productId = await _repository.GetProductIdAsync(id, cancellationToken);
        if (productId == null)
            return OperationResult<ProductColumnSuccessResponseDto>.NotFound();
        if (!await _repository.HasProductAccessAsync(productId.Value, _currentUser.UserId, cancellationToken))
            return OperationResult<ProductColumnSuccessResponseDto>.Forbidden();

        var outcome = await _repository.DeleteAsync(id, productId.Value, request?.DestinationColumnId, _currentUser.UserId, cancellationToken);
        if (outcome.Deletion == null)
            return DeleteRefused(outcome.Status);
        InvalidateListCache(productId.Value);
        await _notifier.ProductColumnDeletedAsync(outcome.Deletion, cancellationToken);
        return OperationResult<ProductColumnSuccessResponseDto>.Success(new ProductColumnSuccessResponseDto
        {
            Message = "Column deleted",
            Success = true
        });
    }

    public async Task<OperationResult<ProductColumnSuccessResponseDto>> ReorderAsync(ReorderColumnsRequest request, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<ProductColumnSuccessResponseDto>();
        if (request?.ColumnOrders == null || request.ColumnOrders.Count == 0)
        {
            return OperationResult<ProductColumnSuccessResponseDto>.Validation("Column order is required");
        }

        var result = await _repository.ReorderAsync(request, _currentUser.UserId, cancellationToken);
        if (result == null)
            return OperationResult<ProductColumnSuccessResponseDto>.Forbidden();

        InvalidateListCache(result.ProductId);
        await _notifier.ProductColumnsReorderedAsync(result, cancellationToken);
        return OperationResult<ProductColumnSuccessResponseDto>.Success(new ProductColumnSuccessResponseDto
        {
            Message = "Columns reordered",
            Success = true
        });
    }

    private static OperationResult<ProductColumnSuccessResponseDto> DeleteRefused(ProductColumnDeleteStatus status) => status switch
    {
        ProductColumnDeleteStatus.DestinationRequired => OperationResult<ProductColumnSuccessResponseDto>.Conflict(
            "The column contains tasks. Choose a column to move them to.", "product_column_not_empty"),
        ProductColumnDeleteStatus.DestinationInvalid => OperationResult<ProductColumnSuccessResponseDto>.Validation(
            "Invalid target column selection", null, "product_column_destination_invalid"),
        _ => OperationResult<ProductColumnSuccessResponseDto>.Forbidden()
    };

    private string GetListCacheKey(int productId, int userId)
    {
        var version = _cache.GetOrCreate(GetListCacheVersionKey(productId), entry =>
        {
            entry.Priority = CacheItemPriority.NeverRemove;
            return 1L;
        });

        return $"product-columns:list:{productId}:{userId}:{version}";
    }

    private void InvalidateListCache(int productId)
    {
        _cache.Set(GetListCacheVersionKey(productId), DateTimeOffset.UtcNow.Ticks, new MemoryCacheEntryOptions
        {
            Priority = CacheItemPriority.NeverRemove
        });
    }

    private static string GetListCacheVersionKey(int productId)
    {
        return $"product-columns:version:{productId}";
    }

    private async Task<OperationResult> ValidateProductAccessAsync(int productId, CancellationToken cancellationToken)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth;

        return await _repository.HasProductAccessAsync(productId, _currentUser.UserId, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.Forbidden();
    }

    private OperationResult ValidateAuthenticated()
    {
        return _currentUser.IsAuthenticated ? OperationResult.Success() : OperationResult.Unauthorized();
    }

    private static bool TryNormalizeColumnStatus(string? status, out string normalizedStatus)
    {
        normalizedStatus = (status ?? "todo").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedStatus))
        {
            normalizedStatus = "todo";
        }

        return normalizedStatus is "todo" or "inprogress" or "review" or "done";
    }
}
