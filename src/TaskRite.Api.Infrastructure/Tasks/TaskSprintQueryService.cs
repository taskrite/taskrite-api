using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskSprintQueryService : ITaskSprintQueryService
{
    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskSprintQueryService> _logger;

    public TaskSprintQueryService(IConfiguration configuration, ILogger<TaskSprintQueryService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<TaskPagedResult<TaskSprintDto>>> GetSprintsAsync(int productId, int page, int pageSize, int userId)
    {
        if (userId == 0)
        {
            return OperationResult<TaskPagedResult<TaskSprintDto>>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
            {
                return OperationResult<TaskPagedResult<TaskSprintDto>>.Forbidden();
            }

            page = page <= 0 ? 1 : page;
            pageSize = pageSize <= 0 ? 20 : Math.Min(pageSize, 250);
            var offset = (page - 1) * pageSize;

            var countParameters = new DynamicParameters();
            countParameters.Add("ProductId", productId);

            var totalCount = await connection.ExecuteScalarAsync<int>(@"
                SELECT COUNT(1)
                FROM TaskSprints
                WHERE ProductId = @ProductId
                  AND IsDeleted = 0", countParameters);

            var parameters = new DynamicParameters();
            parameters.Add("ProductId", productId);
            parameters.Add("Offset", offset);
            parameters.Add("PageSize", pageSize);

            var sprints = (await connection.QueryAsync<TaskSprintDto>(@"
                SELECT
                    Id,
                    ProductId,
                    Name,
                    Goal,
                    Status,
                    CreatedAt,
                    StartDate,
                    EndDate,
                    CapacityPoints,
                    ReviewNotes,
                    RetrospectiveNotes,
                    SprintRevision
                FROM TaskSprints
                WHERE ProductId = @ProductId
                  AND IsDeleted = 0
                ORDER BY
                    CASE Status
                        WHEN 'active' THEN 0
                        WHEN 'planned' THEN 1
                        WHEN 'completed' THEN 2
                        ELSE 3
                    END,
                    Id DESC
                OFFSET @Offset ROWS
                FETCH NEXT @PageSize ROWS ONLY", parameters)).ToList();

            var totalPages = totalCount == 0
                ? 1
                : (int)Math.Ceiling(totalCount / (double)pageSize);

            return OperationResult<TaskPagedResult<TaskSprintDto>>.Success(new TaskPagedResult<TaskSprintDto>
            {
                Items = sprints,
                Page = page,
                PageSize = pageSize,
                TotalCount = totalCount,
                TotalPages = totalPages
            });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load task sprints for product {ProductId}", FailureCode.Of(ex), productId);
            return OperationResult<TaskPagedResult<TaskSprintDto>>.Unexpected("Could not load sprints");
        }
    }
}
