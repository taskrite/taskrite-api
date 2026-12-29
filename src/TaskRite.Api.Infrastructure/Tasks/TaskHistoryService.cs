using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskHistoryService : ITaskHistoryService
{
    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskHistoryService> _logger;

    public TaskHistoryService(IConfiguration configuration, ILogger<TaskHistoryService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<IReadOnlyList<TaskHistoryDto>>> GetHistoryAsync(int taskId, int userId)
    {
        try
        {
            if (userId == 0)
            {
                return OperationResult<IReadOnlyList<TaskHistoryDto>>.Unauthorized("Invalid token");
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var productId = await connection.QueryFirstOrDefaultAsync<int?>(
                "SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0",
                new { Id = taskId });

            if (productId == null)
            {
                return OperationResult<IReadOnlyList<TaskHistoryDto>>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId))
            {
                return OperationResult<IReadOnlyList<TaskHistoryDto>>.Forbidden("You do not have permission for this task");
            }

            var history = await connection.QueryAsync<TaskHistoryDto>(
                @"
                    SELECT
                        ID AS Id,
                        Task_ID AS TaskId,
                        Action_Type AS ActionType,
                        Field_Changed AS FieldChanged,
                        Old_Value AS OldValue,
                        New_Value AS NewValue,
                        Actor_User_ID AS ActorUserId,
                        Actor_Name AS ActorName,
                        Actor_Department AS ActorDepartment,
                        Notes,
                        Created_At AS CreatedAt
                    FROM Task_History
                    WHERE Task_ID = @TaskId
                    ORDER BY Created_At DESC, ID DESC",
                new { TaskId = taskId });

            return OperationResult<IReadOnlyList<TaskHistoryDto>>.Success(history.ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load task history for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<IReadOnlyList<TaskHistoryDto>>.Unexpected("Could not load task history");
        }
    }
}
