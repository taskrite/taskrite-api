using System.Data.Common;
using System.Diagnostics;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Infrastructure.ProductColumns;

public sealed class ProductColumnRepository : IProductColumnRepository
{
    private const int SlowQueryThresholdMs = 1000;
    private static readonly TimeSpan CreateLockTimeout = TimeSpan.FromSeconds(10);
    private const string ColumnList = "Id,ProductId,ColumnName,ColumnLabel,ColumnOrder,Icon,Color,Status,IsDefault,WipLimit";

    private readonly IConfiguration _configuration;
    private readonly INotificationDispatcher? _notifications;
    private readonly TaskRiteDatabase _database;
    private readonly ILogger<ProductColumnRepository> _logger;

    public ProductColumnRepository(IConfiguration configuration, ILogger<ProductColumnRepository> logger, INotificationDispatcher? notifications = null)
    {
        _configuration = configuration;
        _notifications = notifications;
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<int> CountActiveAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM ProductColumns WHERE ProductId = @ProductId AND IsDeleted = 0",
            new { ProductId = productId },
            cancellationToken: cancellationToken));
    }

    public async Task<(bool HasAccess, IReadOnlyCollection<ProductColumnDto> Columns)> ListForUserAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        var totalStopwatch = Stopwatch.StartNew();
        var openElapsedMs = 0L;
        var queryElapsedMs = 0L;

        await using var connection = _database.CreateConnection();
        var sql = @"SELECT COUNT(1) FROM dbo.Products p WHERE p.ID=@ProductId AND "
            + ProductMembershipAccess.EligibleMemberPredicate + @";

            SELECT " + ColumnList + @"
            FROM ProductColumns
            WHERE ProductId = @ProductId AND IsDeleted = 0
            ORDER BY ColumnOrder ASC;";

        try
        {
            var openStopwatch = Stopwatch.StartNew();
            await connection.OpenAsync(cancellationToken);
            openElapsedMs = openStopwatch.ElapsedMilliseconds;

            var queryStopwatch = Stopwatch.StartNew();
            using var grid = await connection.QueryMultipleAsync(new CommandDefinition(sql, new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken));
            var hasAccess = await grid.ReadFirstOrDefaultAsync<int>() > 0;
            var columns = hasAccess
                ? (await grid.ReadAsync<ProductColumnDto>()).ToList()
                : new List<ProductColumnDto>();
            queryElapsedMs = queryStopwatch.ElapsedMilliseconds;

            return (hasAccess, columns);
        }
        finally
        {
            totalStopwatch.Stop();
            if (totalStopwatch.ElapsedMilliseconds >= SlowQueryThresholdMs)
            {
                _logger.LogWarning(
                    "Slow product columns query. ProductId={ProductId}, UserId={UserId}, ElapsedMs={ElapsedMs}, OpenMs={OpenMs}, QueryMs={QueryMs}",
                    productId,
                    userId,
                    totalStopwatch.ElapsedMilliseconds,
                    openElapsedMs,
                    queryElapsedMs);
            }
        }
    }

    public async Task<ProductColumnDto?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<ProductColumnDto>(new CommandDefinition(@"
            SELECT " + ColumnList + @"
            FROM ProductColumns
            WHERE Id = @Id AND IsDeleted = 0",
            new { Id = id },
            cancellationToken: cancellationToken));
    }

    public async Task<int?> GetProductIdAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<int?>(new CommandDefinition(
            "SELECT ProductId FROM ProductColumns WHERE Id = @Id AND IsDeleted = 0",
            new { Id = id },
            cancellationToken: cancellationToken));
    }

    public async Task<(int Id, ProductColumnDto? Column)> CreateAsync(CreateProductColumnRequest request, string normalizedStatus, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, request.ProductId, userId, board: true, cancellationToken: cancellationToken))
            return (0, null);
        // Two new columns at once must not pass the limit together or take the same place on the board.
        if (!await transaction.LockAsync($"TaskRite:ProductColumns:{request.ProductId}", CreateLockTimeout, cancellationToken))
            throw new TimeoutException("Another board column is still being created.");
        var d = connection.Dialect();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM dbo.ProductColumns{d.Hint("UPDLOCK,HOLDLOCK")} WHERE ProductId=@ProductId AND IsDeleted=0", new { request.ProductId }, transaction, cancellationToken: cancellationToken));
        if (count >= ProductColumnService.MaxColumnsPerProduct)
            return (0, null);
        var order = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT ISNULL(MAX(ColumnOrder),-1)+1 FROM dbo.ProductColumns WHERE ProductId=@ProductId AND IsDeleted=0", new { request.ProductId }, transaction, cancellationToken: cancellationToken));
        var id = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.ProductColumns(ProductId,ColumnName,ColumnLabel,ColumnOrder,Icon,Color,Status,IsDefault,CreatedAt,IsDeleted)
            VALUES(@ProductId,@ColumnName,@ColumnLabel,@ColumnOrder,@Icon,@Color,@Status,0,{TurkeySqlTime.Now},0){d.ReturnIdentity()}",
            new { request.ProductId, request.ColumnName, request.ColumnLabel, ColumnOrder = order, Icon = request.Icon ?? "", Color = request.Color ?? "blue", Status = normalizedStatus }, transaction, cancellationToken: cancellationToken));
        var column = await GetInTransactionAsync(connection, transaction, id, request.ProductId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (id, column);
    }

    public async Task<ProductColumnDto?> UpdateAsync(int id, int productId, int userId, UpdateProductColumnRequest request, string normalizedStatus, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId, userId, board: true, cancellationToken: cancellationToken))
            return null;
        var rows = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.ProductColumns SET ColumnLabel=@ColumnLabel,Icon=@Icon,Color=@Color,Status=@Status,UpdatedAt={TurkeySqlTime.Now}
            WHERE Id=@Id AND ProductId=@ProductId AND IsDeleted=0",
            new { Id = id, ProductId = productId, request.ColumnLabel, request.Icon, request.Color, Status = normalizedStatus }, transaction, cancellationToken: cancellationToken));
        if (rows != 1)
            return null;
        var column = await GetInTransactionAsync(connection, transaction, id, productId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return column;
    }

    public async Task<ProductColumnDeleteOutcome> DeleteAsync(int id, int productId, int? destinationColumnId, int deletedByUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId, deletedByUserId, board: true, cancellationToken: cancellationToken))
            return new(ProductColumnDeleteStatus.Denied);
        var columns = await LockColumnsAsync(connection, transaction, productId, [id, destinationColumnId ?? id], cancellationToken);
        if (!columns.TryGetValue(id, out var source))
            return new(ProductColumnDeleteStatus.Denied);
        BoardColumn? destination = null;
        if (destinationColumnId.HasValue && (destinationColumnId == id || !columns.TryGetValue(destinationColumnId.Value, out destination)))
            return new(ProductColumnDeleteStatus.DestinationInvalid);

        var mover = new TaskColumnMover(_configuration, connection, transaction, productId, deletedByUserId);
        var taskIds = await mover.LockTasksAsync(id, cancellationToken);
        IReadOnlyList<TaskOrderRankDto> ranks = [];
        if (taskIds.Count > 0)
        {
            if (destination == null)
                return new(ProductColumnDeleteStatus.DestinationRequired);
            if (!await mover.CanMoveAsync(taskIds, cancellationToken))
                return new(ProductColumnDeleteStatus.Denied);
            ranks = await mover.MoveAsync(taskIds, source, destination, cancellationToken);
        }

        var rows = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.ProductColumns SET IsDeleted=1,UpdatedAt={TurkeySqlTime.Now},DeletedAt={TurkeySqlTime.Now},DeletedBy=@DeletedBy
            WHERE Id=@Id AND ProductId=@ProductId AND IsDeleted=0",
            new { Id = id, ProductId = productId, DeletedBy = deletedByUserId.ToString() }, transaction, cancellationToken: cancellationToken));
        if (rows != 1)
            return new(ProductColumnDeleteStatus.Denied);
        await transaction.CommitAsync(cancellationToken);

        foreach (var taskId in taskIds)
            await TaskWatcherNotifications.NotifyAsync(connection, _notifications, _logger, taskId, deletedByUserId, TaskWatcherNotifications.MovedKind);
        return new(ProductColumnDeleteStatus.Deleted,
            new ProductColumnDeletion(id, productId, taskIds.Count > 0 ? destinationColumnId : null, taskIds, ranks));
    }

    private static async Task<Dictionary<int, BoardColumn>> LockColumnsAsync(
        DbConnection connection, DbTransaction transaction, int productId, IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        // Exclusive from the start: writers of tasks hold their target column shared (TaskColumnLock) and must finish first.
        var d = connection.Dialect();
        return (await connection.QueryAsync<BoardColumn>(new CommandDefinition($@"
            SELECT Id,ColumnLabel,Status FROM dbo.ProductColumns{d.Hint("XLOCK,HOLDLOCK")}
            WHERE ProductId=@ProductId AND Id IN @Ids AND IsDeleted=0 ORDER BY Id{d.ForUpdate()}",
            new { ProductId = productId, Ids = ids.Distinct() }, transaction, cancellationToken: cancellationToken))).ToDictionary(column => column.Id);
    }

    public async Task<ProductColumnReorderResult?> ReorderAsync(ReorderColumnsRequest request, int userId, CancellationToken cancellationToken = default)
    {
        var items = request.ColumnOrders;
        if (items.Count == 0 || items.Any(item => item.ColumnId <= 0 || item.Order < 0) || items.Select(item => item.ColumnId).Distinct().Count() != items.Count)
            return null;
        // Preliminary lookup is not authority. Every row is rebound to this product under the mutation transaction.
        var productId = await GetProductIdAsync(items[0].ColumnId, cancellationToken);
        if (productId == null)
            return null;
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId.Value, userId, board: true, cancellationToken: cancellationToken))
            return null;
        var columns = await LockColumnsAsync(connection, transaction, productId.Value, items.Select(item => item.ColumnId), cancellationToken);
        if (columns.Count != items.Count)
            return null;
        foreach (var item in items.OrderBy(entry => entry.ColumnId))
        {
            var affected = await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.ProductColumns SET ColumnOrder=@ColumnOrder,UpdatedAt={TurkeySqlTime.Now}
                WHERE Id=@Id AND ProductId=@ProductId AND IsDeleted=0",
                new { Id = item.ColumnId, ProductId = productId.Value, ColumnOrder = item.Order }, transaction, cancellationToken: cancellationToken));
            if (affected != 1)
                throw new InvalidOperationException("Column changed during reorder.");
        }
        await transaction.CommitAsync(cancellationToken);
        return new ProductColumnReorderResult { ProductId = productId.Value, ColumnOrders = items };
    }

    private static Task<ProductColumnDto?> GetInTransactionAsync(DbConnection connection, DbTransaction transaction, int id, int productId, CancellationToken cancellationToken)
        => connection.QuerySingleOrDefaultAsync<ProductColumnDto>(new CommandDefinition(
            "SELECT " + ColumnList + " FROM dbo.ProductColumns WHERE Id=@Id AND ProductId=@ProductId AND IsDeleted=0",
            new { Id = id, ProductId = productId }, transaction, cancellationToken: cancellationToken));
}
