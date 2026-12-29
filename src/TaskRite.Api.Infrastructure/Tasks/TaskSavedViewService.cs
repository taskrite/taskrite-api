using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Saved board and backlog views (migration 0073). <see cref="TaskSavedViewRules"/> decides what a view may hold.
/// Before the migration runs, the list reports <c>Available = false</c> and writes answer 503.
/// </summary>
public sealed class TaskSavedViewService : ITaskSavedViewService
{
    public const int MaxViewsPerUser = 50;
    private const string TableExists = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.TaskSavedViews', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskSavedViewService> _logger;

    public TaskSavedViewService(IConfiguration configuration, ILogger<TaskSavedViewService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<TaskSavedViewListDto>> ListAsync(int productId, string? scope, int userId)
    {
        if (userId <= 0)
            return OperationResult<TaskSavedViewListDto>.Unauthorized("Invalid token");
        if (productId <= 0 || TaskSavedViewRules.NormalizeScope(scope) is not { } normalizedScope)
            return OperationResult<TaskSavedViewListDto>.Validation("Invalid request");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
                return OperationResult<TaskSavedViewListDto>.Forbidden();
            return OperationResult<TaskSavedViewListDto>.Success(await LoadAsync(connection, productId, normalizedScope, userId));
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to list saved task views for product {ProductId}", FailureCode.Of(ex), productId);
            return OperationResult<TaskSavedViewListDto>.Unexpected("Could not load saved views.");
        }
    }

    public async Task<OperationResult<TaskSavedViewListDto>> CreateAsync(CreateTaskSavedViewRequest? request, int userId)
    {
        if (userId <= 0)
            return OperationResult<TaskSavedViewListDto>.Unauthorized("Invalid token");
        if (request == null || request.ProductId <= 0 || TaskSavedViewRules.NormalizeScope(request.Scope) is not { } scope)
            return OperationResult<TaskSavedViewListDto>.Validation("Invalid request");
        if (TaskSavedViewRules.ValidateName(request.Name) is { } invalidName)
            return OperationResult<TaskSavedViewListDto>.Validation(invalidName);
        if (TaskSavedViewRules.NormalizeQuery(scope, request.Query) is not { } query)
            return OperationResult<TaskSavedViewListDto>.Validation("The filters are too long to save.");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            if (!await connection.ExecuteScalarAsync<bool>(TableExists))
                return OperationResult<TaskSavedViewListDto>.ServiceUnavailable("Saved views are not enabled yet.");
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, request.ProductId, userId))
                return OperationResult<TaskSavedViewListDto>.Forbidden();

            await using var dbTx = await connection.BeginLockingTransactionAsync();
            var tx = dbTx;
            var name = request.Name.Trim();
            // The limit and the name are decided on rows that may not exist yet, so a user saves one view at a time.
            if (!await tx.LockAsync($"TaskRite:TaskSavedViews:{request.ProductId}:{userId}:{scope}", TimeSpan.FromSeconds(10)))
                return OperationResult<TaskSavedViewListDto>.Unexpected("Could not save the view.");
            var owned = await connection.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.TaskSavedViews{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE ProductId = @ProductId AND UserId = @userId AND Scope = @scope",
                new { request.ProductId, userId, scope }, tx);
            // Saving under a name you already use replaces that view, so "save" also works as "update".
            var replaced = await connection.ExecuteAsync(
                "UPDATE dbo.TaskSavedViews SET Query = @query, IsShared = @IsShared WHERE ProductId = @ProductId AND UserId = @userId AND Scope = @scope AND Name = @name",
                new { query, request.IsShared, request.ProductId, userId, scope, name }, tx);
            if (replaced == 0)
            {
                if (owned >= MaxViewsPerUser)
                    return OperationResult<TaskSavedViewListDto>.Validation($"You can save at most {MaxViewsPerUser} views on this page.");
                await connection.ExecuteAsync(
                    "INSERT INTO dbo.TaskSavedViews (ProductId, UserId, Scope, Name, Query, IsShared) VALUES (@ProductId, @userId, @scope, @name, @query, @IsShared)",
                    new { request.ProductId, userId, scope, name, query, request.IsShared }, tx);
            }
            await tx.CommitAsync();
            return OperationResult<TaskSavedViewListDto>.Success(await LoadAsync(connection, request.ProductId, scope, userId));
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to save task view for product {ProductId}", FailureCode.Of(ex), request.ProductId);
            return OperationResult<TaskSavedViewListDto>.Unexpected("Could not save the view.");
        }
    }

    public async Task<OperationResult<TaskSavedViewListDto>> DeleteAsync(int viewId, int userId)
    {
        if (userId <= 0)
            return OperationResult<TaskSavedViewListDto>.Unauthorized("Invalid token");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            if (!await connection.ExecuteScalarAsync<bool>(TableExists))
                return OperationResult<TaskSavedViewListDto>.ServiceUnavailable("Saved views are not enabled yet.");
            // Only the owner may delete; someone else's view (shared or not) answers 404 so ids are not probed.
            var view = await connection.QuerySingleOrDefaultAsync<(int ProductId, string Scope)?>(
                "SELECT ProductId, Scope FROM dbo.TaskSavedViews WHERE Id = @viewId AND UserId = @userId", new { viewId, userId });
            if (view is not { } found)
                return OperationResult<TaskSavedViewListDto>.NotFound();
            await connection.ExecuteAsync("DELETE FROM dbo.TaskSavedViews WHERE Id = @viewId AND UserId = @userId", new { viewId, userId });
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, found.ProductId, userId))
                return OperationResult<TaskSavedViewListDto>.Success(new TaskSavedViewListDto { Available = true });
            return OperationResult<TaskSavedViewListDto>.Success(await LoadAsync(connection, found.ProductId, found.Scope, userId));
        }
        catch (DbException ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to delete task view {ViewId}", FailureCode.Of(ex), viewId);
            return OperationResult<TaskSavedViewListDto>.Unexpected("Could not delete the view.");
        }
    }

    private static async Task<TaskSavedViewListDto> LoadAsync(DbConnection connection, int productId, string scope, int userId)
    {
        if (!await connection.ExecuteScalarAsync<bool>(TableExists))
            return new TaskSavedViewListDto();
        var views = (await connection.QueryAsync<TaskSavedViewDto>(@"
            SELECT v.Id, v.Scope, v.Name, v.Query, v.IsShared,
                   CAST(CASE WHEN v.UserId = @userId THEN 1 ELSE 0 END AS bit) AS IsMine,
                   COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), ''), NULLIF(LTRIM(RTRIM(u.Username)), ''), 'User') AS OwnerName
            FROM dbo.TaskSavedViews v
            JOIN dbo.Users u ON u.ID = v.UserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE v.ProductId = @productId AND v.Scope = @scope AND (v.UserId = @userId OR v.IsShared = 1)
            ORDER BY CASE WHEN v.UserId = @userId THEN 0 ELSE 1 END, v.Name, v.Id", new { productId, scope, userId })).ToList();
        return new TaskSavedViewListDto { Available = true, Views = views };
    }
}
