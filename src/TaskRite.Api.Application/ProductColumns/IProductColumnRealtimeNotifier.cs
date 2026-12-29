using TaskRite.Api.Application.ProductColumns.Models;

namespace TaskRite.Api.Application.ProductColumns;

public interface IProductColumnRealtimeNotifier
{
    Task ProductColumnUpdatedAsync(ProductColumnDto column, CancellationToken cancellationToken = default);
    Task ProductColumnDeletedAsync(ProductColumnDeletion deletion, CancellationToken cancellationToken = default);
    Task ProductColumnsReorderedAsync(ProductColumnReorderResult result, CancellationToken cancellationToken = default);
}


