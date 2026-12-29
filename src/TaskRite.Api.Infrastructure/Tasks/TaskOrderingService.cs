using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Persists manual ordering in dbo.TaskOrderRanks in one transaction and one statement batch.
/// Ranks are positions inside the list the user sees (a board column or a planner section page):
/// rank = offset + index + 1. Tasks outside the submitted list keep their ranks.
/// </summary>
public sealed class TaskOrderingService : ITaskOrderingService
{
    public const int MaxTasksPerRequest = 1000;
    public const int MaxOffset = 1_000_000;

    private readonly TaskRiteDatabase _database;
    private readonly IRealtimeNotifier? _realtime;
    private readonly ILogger<TaskOrderingService> _logger;

    public TaskOrderingService(IConfiguration configuration, ILogger<TaskOrderingService> logger, IRealtimeNotifier? realtime = null)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
        _realtime = realtime;
    }

    public static string? Validate(ReorderTasksRequest? request)
    {
        if (request is null)
            return "The ordering request cannot be empty.";
        if (request.ProductId <= 0)
            return "Select a valid product.";
        if (TaskOrderScopes.Normalize(request.Scope) is null)
            return "The ordering scope must be 'board' or 'backlog'.";
        if (request.TaskIds is null || request.TaskIds.Count == 0)
            return "The list of tasks to order cannot be empty.";
        if (request.TaskIds.Count > MaxTasksPerRequest)
            return $"At most {MaxTasksPerRequest} tasks can be ordered at once.";
        if (request.TaskIds.Any(id => id <= 0))
            return "Invalid task ID.";
        if (request.TaskIds.Distinct().Count() != request.TaskIds.Count)
            return "The task list cannot contain duplicates.";
        if (request.Offset < 0 || request.Offset > MaxOffset)
            return "Invalid ordering start.";
        if (request.MovedTaskId is { } moved && !request.TaskIds.Contains(moved))
            return "The moved task must be in the list.";
        return null;
    }

    public static List<TaskOrderRankDto> BuildRanks(IReadOnlyList<int> taskIds, int offset) =>
        taskIds.Select((id, index) => new TaskOrderRankDto { TaskId = id, Rank = offset + index + 1 }).ToList();

    public async Task<OperationResult<TaskOrderChangedDto>> ReorderAsync(int userId, ReorderTasksRequest? request, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return OperationResult<TaskOrderChangedDto>.Unauthorized("Invalid token");
        var validation = Validate(request);
        if (validation is not null || request is null)
            return OperationResult<TaskOrderChangedDto>.Validation(validation ?? "The ordering request cannot be empty.");
        var scope = TaskOrderScopes.Normalize(request.Scope)!;

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync(cancellationToken);

            if (!await TaskOrderingSchema.EnsureAsync(connection, ct: cancellationToken))
                return OperationResult<TaskOrderChangedDto>.ServiceUnavailable("Task ordering is not ready yet (migration 0061).");

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, request.ProductId, userId, cancellationToken))
                return OperationResult<TaskOrderChangedDto>.Forbidden();

            if (!await CanReorderAsync(connection, scope, request, userId, cancellationToken))
                return OperationResult<TaskOrderChangedDto>.Forbidden("You do not have permission to order this list.");

            var ranks = BuildRanks(request.TaskIds, request.Offset);
            if (!await SaveRanksAsync(connection, request, scope, ranks, userId, cancellationToken))
                return OperationResult<TaskOrderChangedDto>.Conflict("The list changed; reload the page and try again.", "task_order_stale");

            var result = new TaskOrderChangedDto { ProductId = request.ProductId, Scope = scope, Ranks = ranks };
            await PublishAsync(result);
            return OperationResult<TaskOrderChangedDto>.Success(result);
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to reorder tasks for product {ProductId} scope {Scope}", FailureCode.Of(ex), request.ProductId, scope);
            return OperationResult<TaskOrderChangedDto>.Unexpected("Could not save the task order.");
        }
    }

    /// <returns>False, with nothing written, when a listed task was deleted or moved to another product.</returns>
    private static async Task<bool> SaveRanksAsync(
        DbConnection connection, ReorderTasksRequest request, string scope, List<TaskOrderRankDto> ranks, int userId, CancellationToken cancellationToken)
    {
        await using var dbTx = await connection.BeginTransactionAsync(cancellationToken);
        var tx = dbTx;
        try
        {
            var d = connection.Dialect();
            var locked = await connection.QueryAsync<int>(new CommandDefinition($@"
                SELECT Id FROM dbo.Tasks{d.Hint("UPDLOCK,HOLDLOCK")}
                WHERE ProductId = @ProductId AND IsDeleted = 0 AND Id IN @Ids ORDER BY Id{d.ForUpdate()}",
                new { request.ProductId, Ids = request.TaskIds }, tx, cancellationToken: cancellationToken));
            if (locked.Count() != request.TaskIds.Count)
            {
                await tx.RollbackAsync(cancellationToken);
                return false;
            }

            await TaskOrderRankStore.SaveAsync(connection, tx, request.ProductId, scope, ranks, userId, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    private static async Task<bool> CanReorderAsync(DbConnection connection, string scope, ReorderTasksRequest request, int userId, CancellationToken ct)
    {
        // Owner, manager or "edit other tasks" may arrange any list.
        if (await TaskWriteAuthorization.CanEditAnyAsync(connection, request.ProductId, userId, ct))
            return true;
        if (scope == TaskOrderScopes.Backlog && await TaskWriteAuthorization.CanManageSprintsAsync(connection, request.ProductId, userId, ct))
            return true;
        // Others may position a task they are allowed to edit (same rule as moving it between columns).
        return request.MovedTaskId is { } moved && await TaskWriteAuthorization.CanEditAsync(connection, moved, request.ProductId, userId, ct);
    }

    private async Task PublishAsync(TaskOrderChangedDto payload)
    {
        if (_realtime is null)
            return;
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(payload.ProductId)).SendAsync("TaskOrderChanged", payload);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Failed to publish TaskOrderChanged for product {ProductId}.", FailureCode.Of(ex), payload.ProductId);
        }
    }
}
