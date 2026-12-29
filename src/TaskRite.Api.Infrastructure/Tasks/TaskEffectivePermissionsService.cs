using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskEffectivePermissionsService : ITaskEffectivePermissionsService
{
    private readonly TaskRiteDatabase _database;

    public TaskEffectivePermissionsService(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<OperationResult<TaskEffectivePermissionsDto>> GetTaskAsync(int taskId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var product = await TaskWriteAuthorization.GetActiveTaskProductIdAsync(connection, taskId, cancellationToken);
        if (!product.HasValue)
            return OperationResult<TaskEffectivePermissionsDto>.NotFound();
        if (!await TaskWriteAuthorization.CanReadAsync(connection, product.Value, userId, cancellationToken))
            return OperationResult<TaskEffectivePermissionsDto>.Forbidden();
        var edit = await TaskWriteAuthorization.CanEditAsync(connection, taskId, product.Value, userId, cancellationToken);
        var delete = await TaskWriteAuthorization.CanDeleteAsync(connection, product.Value, userId, cancellationToken);
        var sprint = await TaskWriteAuthorization.CanManageSprintsAsync(connection, product.Value, userId, cancellationToken);
        // Recheck eligibility after discovery; mutations always re-authorize independently.
        if (!await TaskWriteAuthorization.CanReadAsync(connection, product.Value, userId, cancellationToken))
            return OperationResult<TaskEffectivePermissionsDto>.Forbidden();
        return OperationResult<TaskEffectivePermissionsDto>.Success(
            new TaskEffectivePermissionsDto(1, taskId, product.Value, userId, true, edit, edit, delete, sprint));
    }

    public async Task<OperationResult<ProductTaskEffectivePermissionsDto>> GetProductAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        if (!await TaskWriteAuthorization.CanReadAsync(connection, productId, userId, cancellationToken))
            return OperationResult<ProductTaskEffectivePermissionsDto>.Forbidden();
        var sprint = await TaskWriteAuthorization.CanManageSprintsAsync(connection, productId, userId, cancellationToken);
        var delete = await TaskWriteAuthorization.CanDeleteAsync(connection, productId, userId, cancellationToken);
        return OperationResult<ProductTaskEffectivePermissionsDto>.Success(new ProductTaskEffectivePermissionsDto(1, productId, userId, sprint, delete));
    }
}
