using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskSprintAssignmentService : ITaskSprintAssignmentService
{
    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<TaskSprintAssignmentService> _logger;

    public TaskSprintAssignmentService(
        IConfiguration configuration,
        IRealtimeNotifier realtime,
        ILogger<TaskSprintAssignmentService> logger)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _realtime = realtime;
        _logger = logger;
    }

    public async Task<OperationResult<SuccessResponseDto>> UpdateTaskSprintsAsync(
        int taskId,
        int userId,
        UpdateTaskSprintsRequest request)
    {
        if (userId == 0)
        {
            return OperationResult<SuccessResponseDto>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var task = await connection.QueryFirstOrDefaultAsync<TaskLookupDto>(@"
                SELECT Id, ProductId
                FROM Tasks
                WHERE Id = @Id
                  AND IsDeleted = 0",
                new { Id = taskId });

            if (task == null)
            {
                return OperationResult<SuccessResponseDto>.NotFound();
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden();
            }

            if (!await TaskWriteAuthorization.CanEditAsync(connection, taskId, task.ProductId, userId))
            {
                return OperationResult<SuccessResponseDto>.Forbidden();
            }

            if (!request.ExpectedSprintRevision.HasValue || request.ExpectedSprintRevision < 0)
                return OperationResult<SuccessResponseDto>.PreconditionRequired("Sprint revision is required");

            var sprintIds = request.SprintIds?.Distinct().ToList() ?? new List<int>();
            foreach (var sprintId in sprintIds)
            {
                if (!await TaskSprintLookup.SprintBelongsToProductAsync(connection, sprintId, task.ProductId))
                {
                    return OperationResult<SuccessResponseDto>.Validation("Invalid sprint selection");
                }
            }

            var oldSprintNames = await GetAssignedSprintNamesAsync(connection, taskId);

            TaskSprintChangeSnapshot? updatedTask;

            await using (var dbTx = await connection.BeginTransactionAsync())
            {
                var tx = dbTx;

                try
                {
                    await TaskConcurrency.ArmAsync(_configuration, connection, tx, taskId, userId, request.ExpectedRevision);
                    // The task row is the single compare-and-swap point for every sprint writer.
                    var revisionUpdated = await connection.ExecuteAsync(@"
                        UPDATE Tasks SET SprintRevision = SprintRevision + 1
                        WHERE Id = @TaskId AND IsDeleted = 0 AND SprintRevision = @ExpectedSprintRevision",
                        new { TaskId = taskId, request.ExpectedSprintRevision }, tx);
                    if (revisionUpdated != 1)
                    {
                        await TaskConcurrency.RollbackAsync(tx);
                        return OperationResult<SuccessResponseDto>.Conflict("Sprint membership changed; reload and try again");
                    }

                    await ReplaceAssignmentsAsync(connection, tx, taskId, userId, sprintIds);

                    var newSprintNames = await GetSprintNamesAsync(connection, tx, sprintIds);
                    var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
                    await TaskHistoryWriter.AddAsync(
                        connection,
                        actor,
                        taskId,
                        "Field Updated",
                        "Sprint",
                        string.Join(", ", oldSprintNames),
                        string.Join(", ", newSprintNames),
                        sprintIds.Count == 0 ? "Task moved to the backlog" : "Task sprint memberships updated",
                        tx);

                    updatedTask = await TaskSprintChangeSnapshot.LoadAsync(connection, tx, _configuration, taskId);
                    await tx.CommitAsync();
                }
                catch
                {
                    await TaskConcurrency.RollbackAsync(tx);
                    throw;
                }
            }

            if (updatedTask != null)
            {
                await PublishTaskUpdatedAsync(connection, updatedTask);
            }

            return OperationResult<SuccessResponseDto>.Success(new SuccessResponseDto
            {
                Message = "Sprint memberships updated",
                Revision = updatedTask?.Revision,
                Task = TaskConcurrency.Enabled(_configuration) ? updatedTask : null,
                SprintRevision = request.ExpectedSprintRevision!.Value + 1,
                Success = true
            });
        }
        catch (TaskConcurrencyException ex)
        {
            return TaskConcurrency.Failure<SuccessResponseDto>(ex);
        }
        catch (DbException) when (TaskConcurrency.Enabled(_configuration))
        {
            return OperationResult<SuccessResponseDto>.ServiceUnavailable("Task store unavailable.");
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to update task sprint assignments for task {TaskId}", FailureCode.Of(ex), taskId);
            return OperationResult<SuccessResponseDto>.Unexpected("Could not update sprint memberships");
        }
    }

    public Task<OperationResult<SuccessResponseDto>> UpdateTaskSprintAsync(
        int taskId,
        int userId,
        UpdateTaskSprintRequest request)
    {
        var sprintIds = request.SprintId.HasValue
            ? new List<int> { request.SprintId.Value }
            : new List<int>();

        return UpdateTaskSprintsAsync(taskId, userId, new UpdateTaskSprintsRequest
        {
            SprintIds = sprintIds,
            ExpectedSprintRevision = request.ExpectedSprintRevision,
            ExpectedRevision = request.ExpectedRevision
        });
    }

    private static async Task<List<string>> GetAssignedSprintNamesAsync(DbConnection connection, int taskId) =>
        (await connection.QueryAsync<string>(@"
            SELECT ts.Name
            FROM TaskSprintAssignments tsa
            INNER JOIN TaskSprints ts
                ON ts.Id = tsa.SprintId
               AND ts.IsDeleted = 0
            WHERE tsa.TaskId = @TaskId
              AND tsa.IsDeleted = 0
            ORDER BY ts.Id",
            new { TaskId = taskId })).ToList();

    private static async Task<List<string>> GetSprintNamesAsync(DbConnection connection, DbTransaction tx, List<int> sprintIds)
    {
        if (sprintIds.Count == 0)
            return [];

        return (await connection.QueryAsync<string>(@"
            SELECT Name
            FROM TaskSprints
            WHERE Id IN @SprintIds
              AND IsDeleted = 0
            ORDER BY Id",
            new { SprintIds = sprintIds },
            tx)).ToList();
    }

    /// <summary>Ends the memberships that are not in <paramref name="sprintIds"/> and adds the missing ones; kept memberships are not touched.</summary>
    private static async Task ReplaceAssignmentsAsync(DbConnection connection, DbTransaction tx, int taskId, int userId, List<int> sprintIds)
    {
        await connection.ExecuteAsync($@"
            UPDATE TaskSprintAssignments
            SET IsDeleted = 1,
                DeletedAt = {TurkeySqlTime.Now},
                DeletedBy = @UserId
            WHERE TaskId = @TaskId
              AND IsDeleted = 0 AND SprintId NOT IN @PlanningSprintIds",
            new { TaskId = taskId, UserId = userId, PlanningSprintIds = sprintIds },
            tx);

        foreach (var sprintId in sprintIds)
        {
            // The caller has updated the task row, which every sprint writer does first.
            await connection.ExecuteAsync($@"
                INSERT INTO TaskSprintAssignments
                (TaskId, SprintId, AddedAt, AddedBy, IsDeleted)
                SELECT @TaskId, @SprintId, SYSUTCDATETIME(), @UserId, 0
                WHERE NOT EXISTS(
                    SELECT 1 FROM dbo.TaskSprintAssignments{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
                    WHERE TaskId=@TaskId AND SprintId=@SprintId AND IsDeleted=0)",
                new { TaskId = taskId, SprintId = sprintId, UserId = userId },
                tx);
        }
    }

    private async Task PublishTaskUpdatedAsync(DbConnection connection, TaskSprintChangeSnapshot task)
    {
        try
        {
            var realtimePayload = await task.BuildRealtimePayloadAsync(connection);
            await _realtime.Clients.Group(SignalRGroupNames.Product(task.ProductId))
                .SendAsync("TaskUpdated", realtimePayload);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Failed to publish TaskUpdated realtime event for task {TaskId}.", FailureCode.Of(ex), task.Id);
        }
    }

    private sealed class TaskLookupDto
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
    }
}
