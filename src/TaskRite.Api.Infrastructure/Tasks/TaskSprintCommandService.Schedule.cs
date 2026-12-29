using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed partial class TaskSprintCommandService
{
    public async Task<OperationResult<SprintScheduleResult>> UpdateScheduleAsync(int sprintId, UpdateSprintScheduleRequest request, int userId)
    {
        if (userId <= 0)
            return OperationResult<SprintScheduleResult>.Unauthorized();
        if (request.StartDate == default || request.EndDate == default || request.StartDate > request.EndDate)
            return OperationResult<SprintScheduleResult>.Validation("Invalid date range.");
        if (request.ExpectedSprintRevision is null)
            return OperationResult<SprintScheduleResult>.PreconditionRequired("Sprint revision is required.");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            var productId = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT ProductId FROM dbo.TaskSprints WHERE Id=@sprintId AND IsDeleted=0", new { sprintId });
            if (productId is null)
                return OperationResult<SprintScheduleResult>.NotFound();

            await using var tx = await connection.BeginLockingTransactionAsync();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId, transaction: tx)
                || !await TaskWriteAuthorization.CanManageSprintsAsync(connection, productId.Value, userId, tx: tx))
                return OperationResult<SprintScheduleResult>.Forbidden();

            await SprintPlanningStore.LockProductAsync(tx, productId.Value);
            var d = _database.Dialect;
            var before = await connection.QuerySingleOrDefaultAsync<PlanningSprint>($"""
                SELECT Id,ProductId,Status,StartDate,EndDate,SprintRevision
                FROM dbo.TaskSprints{d.Hint("UPDLOCK,HOLDLOCK")}
                WHERE Id=@sprintId AND ProductId=@productId AND IsDeleted=0{d.ForUpdate()}
                """, new { sprintId, productId }, tx);
            if (before is null || !SprintPlanningRules.CanEditSchedule(before.Status, before.SprintRevision, request.ExpectedSprintRevision.Value))
                return OperationResult<SprintScheduleResult>.Conflict("The sprint changed or its dates cannot be edited.", "sprint_state_conflict");

            var updated = await connection.QuerySingleOrDefaultAsync<SprintScheduleResult>($"""
                UPDATE dbo.TaskSprints{d.Hint("UPDLOCK,HOLDLOCK")}SET StartDate=@StartDate,EndDate=@EndDate,SprintRevision=SprintRevision+1,
                  UpdatedAt={TurkeySqlTime.Now},UpdatedBy=@userId
                {d.Output("inserted.Id,inserted.StartDate,inserted.EndDate,inserted.SprintRevision")}
                WHERE Id=@sprintId AND ProductId=@productId AND IsDeleted=0 AND Status IN('planned','active') AND SprintRevision=@ExpectedSprintRevision{d.Returning("Id,StartDate,EndDate,SprintRevision")}
                """,
                new
                {
                    sprintId,
                    productId,
                    userId,
                    StartDate = request.StartDate.ToDateTime(TimeOnly.MinValue),
                    EndDate = request.EndDate.ToDateTime(TimeOnly.MinValue),
                    request.ExpectedSprintRevision
                }, tx);
            if (updated is null)
                return OperationResult<SprintScheduleResult>.Conflict("The sprint changed or its dates cannot be edited. Reload and try again.", "sprint_state_conflict");

            await connection.ExecuteAsync("""
                INSERT INTO dbo.SprintScheduleAudit(SprintId,ProductId,UserId,OldStartDate,OldEndDate,NewStartDate,NewEndDate,OldRevision,NewRevision)
                VALUES(@sprintId,@productId,@userId,@OldStart,@OldEnd,@StartDate,@EndDate,@OldRevision,@SprintRevision)
                """,
                new
                {
                    sprintId,
                    productId,
                    userId,
                    OldStart = before.StartDate,
                    OldEnd = before.EndDate,
                    updated.StartDate,
                    updated.EndDate,
                    OldRevision = before.SprintRevision,
                    updated.SprintRevision
                }, tx);
            await SprintEventOutbox.EnqueueAsync(connection, tx, sprintId, productId.Value, "SprintUpdated");
            await tx.CommitAsync();
            await TryDispatchPlanningEventsAsync();
            return OperationResult<SprintScheduleResult>.Success(updated);
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Sprint schedule update failed {SprintId}", FailureCode.Of(ex), sprintId);
            return OperationResult<SprintScheduleResult>.Unexpected("Could not update the sprint dates.");
        }
    }
}
