using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Infrastructure.ProductColumns;
using static TaskRite.Api.DatabaseTests.TaskServices;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class ProductColumnTests(TestDatabase test)
{
    private readonly ProductColumnRepository _columns = new(test.Configuration, NullLogger<ProductColumnRepository>.Instance);
    private readonly TaskServices _tasks = new(test.Configuration);

    [Fact]
    public async Task A_column_is_created_changed_and_read()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;

        var (id, created) = await _columns.CreateAsync(New(product, "İnceleme"), "review", user);
        Assert.Equal((id, "İnceleme", 2, "review", false), (created!.Id, created.ColumnLabel, created.ColumnOrder, created.Status, created.IsDefault));
        var updated = await _columns.UpdateAsync(id, product.Id, user, new() { ColumnLabel = "Test", Icon = "x", Color = "red" }, "testing");
        Assert.Equal(("Test", "testing"), (updated!.ColumnLabel, updated.Status));

        Assert.Equal("Test", (await _columns.GetAsync(id))!.ColumnLabel);
        Assert.Equal(product.Id, await _columns.GetProductIdAsync(id));
        Assert.Equal(3, await _columns.CountActiveAsync(product.Id));
        Assert.True(await _columns.HasProductAccessAsync(product.Id, user));
        var (hasAccess, columns) = await _columns.ListForUserAsync(product.Id, user);
        Assert.True(hasAccess);
        Assert.Equal([product.TodoColumnId, product.DoneColumnId, id], columns.Select(column => column.Id));

        var stranger = await test.Data.UserAsync();
        Assert.False((await _columns.ListForUserAsync(product.Id, stranger)).HasAccess);
        Assert.Null((await _columns.CreateAsync(New(product, "x"), "todo", stranger)).Column);
        Assert.Null(await _columns.UpdateAsync(id, product.Id, stranger, new() { ColumnLabel = "x" }, "todo"));
    }

    [Fact]
    public async Task Parallel_columns_take_different_places_and_respect_the_limit()
    {
        var product = await test.Data.ProductAsync();
        for (var order = 2; order < ProductColumnService.MaxColumnsPerProduct - 3; order++)
            await test.Data.ColumnAsync(product.Id, "todo", order);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => _columns.CreateAsync(New(product, "column " + i), "todo", product.OwnerUserId))));

        Assert.Equal(3, results.Count(result => result.Column != null));
        Assert.Equal(3, results.Where(result => result.Column != null).Select(result => result.Column!.ColumnOrder).Distinct().Count());
        Assert.Equal(ProductColumnService.MaxColumnsPerProduct, await _columns.CountActiveAsync(product.Id));
    }

    [Fact]
    public async Task Deleting_a_column_moves_its_tasks()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var (first, second) = (await _tasks.CreateTaskAsync(product, "first"), await _tasks.CreateTaskAsync(product, "second"));

        Assert.Equal(ProductColumnDeleteStatus.DestinationRequired, (await _columns.DeleteAsync(product.TodoColumnId, product.Id, null, user)).Status);
        var foreign = await test.Data.ProductAsync();
        Assert.Equal(ProductColumnDeleteStatus.DestinationInvalid, (await _columns.DeleteAsync(product.TodoColumnId, product.Id, foreign.TodoColumnId, user)).Status);
        Assert.Equal(ProductColumnDeleteStatus.Denied, (await _columns.DeleteAsync(product.TodoColumnId, product.Id, product.DoneColumnId, foreign.OwnerUserId)).Status);

        var deleted = await _columns.DeleteAsync(product.TodoColumnId, product.Id, product.DoneColumnId, user);

        Assert.Equal(ProductColumnDeleteStatus.Deleted, deleted.Status);
        Assert.Equal([first, second], deleted.Deletion!.AffectedTaskIds.Order());
        Assert.Equal(product.DoneColumnId, Ok(await _tasks.Details.GetTaskAsync(first, user)).ProductColumnId);
        Assert.Null(await _columns.GetAsync(product.TodoColumnId));
    }

    [Fact]
    public async Task Two_columns_deleted_into_each_other_leave_no_task_behind()
    {
        var product = await test.Data.ProductAsync();
        await _tasks.CreateTaskAsync(product, "a");
        await _tasks.CreateTaskAsync(product, "b", request => request.ProductColumnId = product.DoneColumnId);

        var results = await Task.WhenAll(
            Task.Run(() => _columns.DeleteAsync(product.TodoColumnId, product.Id, product.DoneColumnId, product.OwnerUserId)),
            Task.Run(() => _columns.DeleteAsync(product.DoneColumnId, product.Id, product.TodoColumnId, product.OwnerUserId)));

        Assert.Single(results, result => result.Status == ProductColumnDeleteStatus.Deleted);
        Assert.Equal(0, await test.Data.ScalarAsync<int>("""
            SELECT CAST(COUNT(*) AS int) FROM dbo.Tasks t JOIN dbo.ProductColumns c ON c.Id=t.ProductColumnId WHERE t.ProductId=@Id AND c.IsDeleted=1
            """, new { product.Id }));
    }

    [Fact]
    public async Task Tasks_moved_while_their_target_column_is_deleted_stay_on_the_board()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        for (var round = 0; round < 15; round++)
        {
            var target = await test.Data.ColumnAsync(product.Id, "review", 5);
            var moved = await _tasks.CreateTaskAsync(product, "moved");
            var edited = await _tasks.CreateTaskAsync(product, "edited");
            var deletion = Task.Run(() => _columns.DeleteAsync(target, product.Id, null, user));
            await Task.WhenAll(deletion,
                Task.Run(() => _tasks.Fields.UpdateColumnAsync(moved, user, new() { ProductColumnId = target })),
                Task.Run(() => _tasks.Commands.UpdateTaskAsync(edited, new() { Title = "edited", ProductColumnId = target, Priority = "low" }, user)),
                Task.Run(() => _tasks.Commands.CreateTaskAsync(new() { ProductId = product.Id, Title = "new", ProductColumnId = target, Priority = "low" }, user)));

            Assert.Contains((await deletion).Status, new[] { ProductColumnDeleteStatus.Deleted, ProductColumnDeleteStatus.DestinationRequired });
        }

        Assert.Equal(0, await test.Data.ScalarAsync<int>("""
            SELECT CAST(COUNT(*) AS int) FROM dbo.Tasks t JOIN dbo.ProductColumns c ON c.Id=t.ProductColumnId WHERE t.ProductId=@Id AND c.IsDeleted=1
            """, new { product.Id }));
    }

    [Fact]
    public async Task A_task_waits_for_the_deletion_of_its_target_column()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var taskId = await _tasks.CreateTaskAsync(product, "task");

        var moved = await test.WaitsForAsync(
            (connection, tx) => connection.ExecuteAsync("UPDATE dbo.ProductColumns SET IsDeleted=1 WHERE Id=@DoneColumnId", new { product.DoneColumnId }, tx),
            () => _tasks.Fields.UpdateColumnAsync(taskId, user, new() { ProductColumnId = product.DoneColumnId }));

        Assert.False(moved.Succeeded);
        Assert.Equal(product.TodoColumnId, Ok(await _tasks.Details.GetTaskAsync(taskId, user)).ProductColumnId);
    }

    [Fact]
    public async Task Reordering_changes_all_columns_or_none()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        Task<ProductColumnReorderResult?> ReorderAsync(params int[] ids) => Task.Run(() => _columns.ReorderAsync(
            new() { ColumnOrders = ids.Select((id, order) => new ColumnOrderItem { ColumnId = id, Order = order }).ToList() }, user));

        Assert.NotNull(await ReorderAsync(product.DoneColumnId, product.TodoColumnId));
        Assert.Equal([product.DoneColumnId, product.TodoColumnId], (await _columns.ListForUserAsync(product.Id, user)).Columns.Select(column => column.Id));
        Assert.Null(await ReorderAsync(product.TodoColumnId, (await test.Data.ProductAsync()).TodoColumnId));

        await Task.WhenAll(ReorderAsync(product.TodoColumnId, product.DoneColumnId), ReorderAsync(product.DoneColumnId, product.TodoColumnId));
        Assert.Equal([0, 1], (await _columns.ListForUserAsync(product.Id, user)).Columns.Select(column => column.ColumnOrder));
    }

    [Fact]
    public async Task The_wip_limit_waits_for_a_deletion_and_for_a_withdrawn_membership()
    {
        var product = await test.Data.ProductAsync();
        var manager = await test.Data.NewMemberAsync(product.Id, roleId: 1);
        Ok(await _tasks.Planning.UpdateWipLimitAsync(product.TodoColumnId, manager, new() { WipLimit = 3 }));

        var deleted = await test.WaitsForAsync(
            (connection, tx) => connection.ExecuteAsync("UPDATE dbo.ProductColumns SET IsDeleted=1 WHERE Id=@DoneColumnId", new { product.DoneColumnId }, tx),
            () => _tasks.Planning.UpdateWipLimitAsync(product.DoneColumnId, manager, new() { WipLimit = 4 }));
        var withdrawn = await test.WaitsForAsync(
            (connection, tx) => connection.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@manager", new { product.Id, manager }, tx),
            () => _tasks.Planning.UpdateWipLimitAsync(product.TodoColumnId, manager, new() { WipLimit = 5 }));

        Assert.Equal((OperationErrorType.NotFound, OperationErrorType.Forbidden), (deleted.ErrorType, withdrawn.ErrorType));
        Assert.Equal(3, await test.Data.ScalarAsync<int>("SELECT WipLimit FROM dbo.ProductColumns WHERE Id=@TodoColumnId", new { product.TodoColumnId }));
    }

    private static CreateProductColumnRequest New(TestProduct product, string label) => new() { ProductId = product.Id, ColumnName = "custom", ColumnLabel = label };
}
