using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.ProductColumns;

public sealed class ProductColumnRealtimeNotifier : IProductColumnRealtimeNotifier
{
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<ProductColumnRealtimeNotifier> _logger;

    public ProductColumnRealtimeNotifier(IRealtimeNotifier realtime, ILogger<ProductColumnRealtimeNotifier> logger)
    {
        _realtime = realtime;
        _logger = logger;
    }

    public Task ProductColumnUpdatedAsync(ProductColumnDto column, CancellationToken cancellationToken = default)
        => PublishAsync(column.ProductId, "ProductColumnUpdated", new
        {
            id = column.Id,
            productId = column.ProductId,
            columnName = column.ColumnName,
            columnLabel = column.ColumnLabel,
            columnOrder = column.ColumnOrder,
            icon = column.Icon,
            color = column.Color,
            status = column.Status,
            isDefault = column.IsDefault
        }, cancellationToken);

    public async Task ProductColumnDeletedAsync(ProductColumnDeletion deletion, CancellationToken cancellationToken = default)
    {
        await PublishAsync(deletion.ProductId, "ProductColumnDeleted", new
        {
            id = deletion.Id,
            productId = deletion.ProductId,
            destinationColumnId = deletion.DestinationColumnId,
            affectedTaskIds = deletion.AffectedTaskIds
        }, cancellationToken);
        if (deletion.BoardRanks.Count == 0)
            return;

        await PublishAsync(deletion.ProductId, "TaskOrderChanged", new TaskOrderChangedDto
        {
            ProductId = deletion.ProductId,
            Scope = TaskOrderScopes.Board,
            Ranks = [.. deletion.BoardRanks]
        }, cancellationToken);
    }

    public async Task ProductColumnsReorderedAsync(ProductColumnReorderResult result, CancellationToken cancellationToken = default)
    {
        if (result.ProductId <= 0)
        {
            return;
        }

        var payload = result.ColumnOrders
            .Select(x => new { columnId = x.ColumnId, order = x.Order })
            .ToList();
        await PublishAsync(result.ProductId, "ProductColumnsReordered", payload, cancellationToken);
    }

    private async Task PublishAsync(int productId, string eventName, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(productId)).SendAsync(eventName, payload, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Product column realtime notification failed. Event={EventName}, ProductId={ProductId}", FailureCode.Of(ex), eventName, productId);
        }
    }
}
