using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed partial class TaskSprintCommandService
{
    public async Task<OperationResult> CompleteSprintAsync(int sprintId, CompleteSprintRequest? request, int userId)
    {
        request ??= new();
        if (userId <= 0)
            return OperationResult.Unauthorized();
        if (!SprintCompletionRules.IsWellFormed(sprintId, request))
            return OperationResult.Validation("Invalid sprint completion request.");
        var checksRevisions = SprintCompletionRules.RequiresRevisions(request);
        if (checksRevisions && !SprintCompletionRules.HasRevisions(request))
            return OperationResult.PreconditionRequired("Sprint revision, the task revision list and an idempotency key are required.");
        var requestHash = HashCompletionRequest(sprintId, request);
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            var productId = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT ProductId FROM dbo.TaskSprints WHERE Id=@sprintId AND IsDeleted=0", new { sprintId });
            if (productId is null)
                return OperationResult.NotFound();

            await using var tx = await connection.BeginLockingTransactionAsync();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId.Value, userId, transaction: tx)
                || !await TaskWriteAuthorization.CanManageSprintsAsync(connection, productId.Value, userId, tx: tx))
                return OperationResult.Forbidden();

            await SprintPlanningStore.LockProductAsync(tx, productId.Value);
            if (request.IdempotencyKey is not null)
            {
                var receipt = await FindCompletionReceiptAsync(connection, tx, productId.Value, request.IdempotencyKey);
                if (receipt is not null)
                {
                    var isReplay = receipt.SprintId == sprintId && receipt.UserId == userId && receipt.RequestHash == requestHash;
                    return isReplay
                        ? OperationResult.Success("Sprint completed")
                        : OperationResult.Conflict("The idempotency key was used for a different request.");
                }
            }

            var d = _database.Dialect;
            var sprint = await connection.QuerySingleOrDefaultAsync<PlanningSprint>($"""
                SELECT Id,ProductId,Name,StartDate,EndDate,Status,SprintRevision
                FROM dbo.TaskSprints{d.Hint("UPDLOCK,HOLDLOCK")}
                WHERE Id=@sprintId AND ProductId=@productId AND IsDeleted=0{d.ForUpdate()}
                """, new { sprintId, productId }, tx);
            if (sprint is null)
                return OperationResult.NotFound();
            if (sprint.Status != "active" || request.ExpectedSprintRevision.HasValue && sprint.SprintRevision != request.ExpectedSprintRevision)
                return OperationResult.Conflict("The sprint changed; only the current active sprint can be completed.");
            if (request.UnfinishedDisposition == SprintCompletionRules.MoveToSprint && !await IsTargetAvailableAsync(connection, tx, sprint, request.TargetSprintId))
                return OperationResult.Validation("The target must be an eligible planned sprint of the same product.");

            var tasks = await SprintPlanningStore.LoadScopeAsync(connection, tx, productId.Value, sprintId);
            if (checksRevisions && !SprintPlanningRules.RevisionsMatch(request.ExpectedTaskRevisions, CurrentRevisions(tasks), TaskConcurrency.Enabled(_planningConfiguration)))
                return OperationResult.Conflict("The sprint scope or its tasks changed. Reload and try again.");

            await SprintPlanningStore.CaptureDailyAsync(connection, tx, sprintId, InstallationTimeZone.From(_planningConfiguration));
            await RecordClosureAsync(connection, tx, sprint, tasks, request, userId);
            if (request.UnfinishedDisposition != SprintCompletionRules.KeepInSprint)
                await MoveUnfinishedTasksAsync(connection, tx, sprint, tasks, request, userId);
            await connection.ExecuteAsync($"""
                UPDATE dbo.TaskSprints
                SET Status='completed',CompletedAt={TurkeySqlTime.Now},UpdatedAt={TurkeySqlTime.Now},UpdatedBy=@userId,SprintRevision=SprintRevision+1
                WHERE Id=@sprintId
                """, new { sprintId, userId }, tx);
            if (request.IdempotencyKey is not null)
                await connection.ExecuteAsync("""
                    INSERT INTO dbo.SprintCompletionRequests(ProductId,RequestKey,SprintId,UserId,RequestHash)
                    VALUES(@productId,@IdempotencyKey,@sprintId,@userId,@requestHash)
                    """, new { productId, request.IdempotencyKey, sprintId, userId, requestHash }, tx);
            await SprintEventOutbox.EnqueueAsync(connection, tx, sprintId, productId.Value, "SprintCompleted");
            await tx.CommitAsync();
            await TryDispatchPlanningEventsAsync();
            return OperationResult.Success("Sprint completed");
        }
        catch (TaskConcurrencyException ex)
        {
            return ex.Status switch
            {
                401 => OperationResult.Unauthorized(),
                403 => OperationResult.Forbidden(),
                404 => OperationResult.NotFound(),
                400 => OperationResult.Validation(ex.Message),
                428 => OperationResult.PreconditionRequired(ex.Message),
                409 => OperationResult.Conflict("The task revision changed. Reload the data."),
                _ => OperationResult.ServiceUnavailable("Task updates are not available right now.")
            };
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Sprint completion failed {SprintId}", FailureCode.Of(ex), sprintId);
            return OperationResult.Unexpected("Could not complete the sprint. Reload the data and try again.");
        }
    }

    // Stored with the idempotency key and compared on replay: changing the members or their order breaks replays of
    // requests that were completed before the change.
    private static string HashCompletionRequest(int sprintId, CompleteSprintRequest request) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            sprintId,
            request.UnfinishedDisposition,
            request.TargetSprintId,
            request.SendReportEmail,
            request.ExpectedSprintRevision,
            Tasks = request.ExpectedTaskRevisions?.OrderBy(t => t.TaskId).ToArray()
        }))));

    // The product's sprint lock keeps two requests with the same key apart.
    private static Task<CompletionReceipt?> FindCompletionReceiptAsync(DbConnection connection, DbTransaction tx, int productId, string idempotencyKey) =>
        connection.QuerySingleOrDefaultAsync<CompletionReceipt>($"""
            SELECT SprintId,UserId,RequestHash
            FROM dbo.SprintCompletionRequests{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
            WHERE ProductId=@productId AND RequestKey=@idempotencyKey
            """, new { productId, idempotencyKey }, tx);

    private static async Task<bool> IsTargetAvailableAsync(DbConnection connection, DbTransaction tx, PlanningSprint sprint, int? targetSprintId)
    {
        var d = connection.Dialect();
        var target = await connection.QuerySingleOrDefaultAsync<PlanningSprint>($"""
            SELECT Id,ProductId,Status,StartDate,EndDate,SprintRevision
            FROM dbo.TaskSprints{d.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Id=@targetSprintId AND ProductId=@ProductId AND IsDeleted=0{d.ForUpdate()}
            """, new { targetSprintId, sprint.ProductId }, tx);
        return target is not null
            && SprintPlanningRules.IsTargetAvailable(sprint.Id, target.Id, sprint.ProductId, target.ProductId, target.Status, sprint.EndDate, target.StartDate);
    }

    private static SprintTaskRevision[] CurrentRevisions(SprintPlanningStore.ScopeTask[] tasks) =>
        tasks.Select(t => new SprintTaskRevision { TaskId = t.Id, SprintRevision = t.SprintRevision, Revision = t.Revision }).ToArray();

    /// <summary>Freezes the sprint's totals and its task list; history and velocity read these rows, not the live tasks.</summary>
    private static async Task RecordClosureAsync(
        DbConnection connection,
        DbTransaction tx,
        PlanningSprint sprint,
        SprintPlanningStore.ScopeTask[] tasks,
        CompleteSprintRequest request,
        int userId)
    {
        var completed = tasks.Where(t => t.IsCompleted).ToArray();
        var open = tasks.Where(t => !t.IsCompleted).ToArray();
        await connection.ExecuteAsync("""
            INSERT INTO dbo.SprintClosures(SprintId,ProductId,Name,StartDate,EndDate,CompletedAtUtc,CompletedBy,PlannedStoryPoints,CompletedStoryPoints,IncompleteStoryPoints,TotalTasks,CompletedTasks,IncompleteTasks,UnfinishedDisposition,TargetSprintId,SendReportEmail)
            VALUES(@Id,@ProductId,@Name,@StartDate,@EndDate,SYSUTCDATETIME(),@UserId,@TotalPoints,@DonePoints,@OpenPoints,@Total,@Done,@Open,@UnfinishedDisposition,@TargetSprintId,@SendReportEmail)
            """,
            new
            {
                sprint.Id,
                sprint.ProductId,
                sprint.Name,
                sprint.StartDate,
                sprint.EndDate,
                UserId = userId,
                TotalPoints = SumStoryPoints(tasks),
                DonePoints = SumStoryPoints(completed),
                OpenPoints = SumStoryPoints(open),
                Total = tasks.Length,
                Done = completed.Length,
                Open = open.Length,
                request.UnfinishedDisposition,
                request.TargetSprintId,
                request.SendReportEmail
            }, tx);
        await connection.ExecuteAsync("""
            INSERT INTO dbo.SprintClosureTasks(SprintId,TaskId,Title,StoryPoints,IsCompleted,SprintRevision,MembershipIdsJson)
            VALUES(@SprintId,@Id,@Title,@StoryPoints,@IsCompleted,@SprintRevision,@MembershipIdsJson)
            """, tasks.Select(t => new { SprintId = sprint.Id, t.Id, t.Title, t.StoryPoints, t.IsCompleted, t.SprintRevision, t.MembershipIdsJson }), tx);
    }

    private static long SumStoryPoints(IEnumerable<SprintPlanningStore.ScopeTask> tasks) => tasks.Sum(t => (long)(t.StoryPoints ?? 0));

    /// <summary>Ends the closing sprint's membership of every open task and, when asked, adds it to the target sprint.</summary>
    private async Task MoveUnfinishedTasksAsync(
        DbConnection connection,
        DbTransaction tx,
        PlanningSprint sprint,
        SprintPlanningStore.ScopeTask[] tasks,
        CompleteSprintRequest request,
        int userId)
    {
        var movesToSprint = request.UnfinishedDisposition == SprintCompletionRules.MoveToSprint;
        var newSprintText = movesToSprint
            ? $"Sprint #{request.TargetSprintId}"
            : "Source membership archived; other memberships kept";
        var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
        var addToTargetSql = $"""
            INSERT INTO dbo.TaskSprintAssignments(TaskId,SprintId,AddedAt,AddedBy,IsDeleted)
            SELECT @Id,@TargetSprintId,SYSUTCDATETIME(),@userId,0
            WHERE NOT EXISTS(
              SELECT 1 FROM dbo.TaskSprintAssignments{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
              WHERE TaskId=@Id AND SprintId=@TargetSprintId AND IsDeleted=0)
            """;
        Dictionary<int, SprintTaskRevision>? expectedByTaskId = null;
        foreach (var task in tasks.Where(t => !t.IsCompleted))
        {
            // The caller's revision check already rejected missing or duplicate IDs. Build once,
            // only if an unfinished task actually needs a revision lookup.
            expectedByTaskId ??= request.ExpectedTaskRevisions!.ToDictionary(revision => revision.TaskId);
            var expected = expectedByTaskId[task.Id];
            await TaskConcurrency.ArmAsync(_planningConfiguration, connection, tx, task.Id, userId, expected.Revision);
            var changed = await connection.ExecuteAsync("""
                UPDATE dbo.Tasks SET SprintRevision=SprintRevision+1,
                  BacklogSourceSprintId=CASE WHEN @UnfinishedDisposition='backlog' AND NOT EXISTS(
                    SELECT 1 FROM dbo.TaskSprintAssignments a JOIN dbo.TaskSprints s ON s.Id=a.SprintId AND s.ProductId=@productId
                    WHERE a.TaskId=@Id AND a.SprintId<>@sprintId AND a.IsDeleted=0 AND s.IsDeleted=0 AND s.Status IN('active','planned') AND LOWER(LTRIM(RTRIM(s.Name)))<>'backlog') THEN @sprintId ELSE NULL END
                WHERE Id=@Id AND ProductId=@productId AND IsDeleted=0 AND SprintRevision=@SprintRevision
                """, new { task.Id, productId = sprint.ProductId, sprintId = sprint.Id, task.SprintRevision, request.UnfinishedDisposition }, tx);
            if (changed != 1)
                throw new TaskConcurrencyException(409, "sprint_task_revision_conflict");
            await connection.ExecuteAsync("""
                UPDATE dbo.TaskSprintAssignments SET IsDeleted=1,DeletedAt=SYSUTCDATETIME(),DeletedBy=@userId
                WHERE TaskId=@Id AND SprintId=@sprintId AND IsDeleted=0
                """, new { task.Id, sprintId = sprint.Id, userId }, tx);
            if (movesToSprint)
                await connection.ExecuteAsync(addToTargetSql, new { task.Id, request.TargetSprintId, userId }, tx);
            await TaskHistoryWriter.AddAsync(connection, actor, task.Id, "Field Updated", "Sprint", sprint.Name, newSprintText, "Moved when the sprint was completed", tx);
        }
    }

    private sealed record CompletionReceipt(int SprintId, int UserId, string RequestHash);
}
