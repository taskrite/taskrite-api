using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Tasks;
using static TaskRite.Api.DatabaseTests.TaskServices;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class SprintTests(TestDatabase test)
{
    private readonly TaskServices _tasks = new(test.Configuration);

    [Fact]
    public async Task A_sprint_is_planned_activated_and_rescheduled()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var sprintId = await _tasks.CreateSprintAsync(product, "First");
        await _tasks.CreateTaskAsync(product, "planned work", request =>
        {
            request.SprintIds = [sprintId];
            request.StoryPoints = 5;
        });

        Ok(await _tasks.Sprints.ActivateSprintAsync(sprintId, user));
        Assert.Equal(5L, await test.Data.ScalarAsync<long>("SELECT StoryPoints FROM dbo.SprintCommitments WHERE SprintId=@sprintId", new { sprintId }));
        Assert.Equal("sprint_not_planned", (await _tasks.Sprints.ActivateSprintAsync(sprintId, user)).Code);
        var second = await _tasks.CreateSprintAsync(product, "Second");
        Assert.Equal("sprint_already_active", (await _tasks.Sprints.ActivateSprintAsync(second, user)).Code);

        var current = await SprintAsync(product, sprintId);
        Assert.Equal("active", current.Status);
        var start = DateOnly.FromDateTime(TurkeyTime.Now.Date);
        var schedule = new UpdateSprintScheduleRequest { StartDate = start, EndDate = start.AddDays(20), ExpectedSprintRevision = current.SprintRevision };
        var moved = Ok(await _tasks.Sprints.UpdateScheduleAsync(sprintId, schedule, user));
        Assert.Equal(current.SprintRevision + 1, moved.SprintRevision);
        Assert.Equal(start.AddDays(20).ToDateTime(TimeOnly.MinValue), moved.EndDate);
        Assert.Equal("sprint_state_conflict", (await _tasks.Sprints.UpdateScheduleAsync(sprintId, schedule, user)).Code);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.SprintScheduleAudit WHERE SprintId=@sprintId", new { sprintId }));
        Assert.Contains("SprintUpdated", _tasks.Events.Names);

        var notes = Ok(await _tasks.Planning.UpdateSprintNotesAsync(sprintId, user, new() { ReviewNotes = " İyi geçti ", RetrospectiveNotes = "" }));
        Assert.Equal(("İyi geçti", null), (notes.ReviewNotes, notes.RetrospectiveNotes));
    }

    [Fact]
    public async Task Only_one_of_two_sprints_becomes_active()
    {
        var product = await test.Data.ProductAsync();
        var sprints = new[] { await _tasks.CreateSprintAsync(product, "A"), await _tasks.CreateSprintAsync(product, "B"), await _tasks.CreateSprintAsync(product, "C") };

        var results = await Task.WhenAll(sprints.Select(id => Task.Run(() => _tasks.Sprints.ActivateSprintAsync(id, product.OwnerUserId))));

        Assert.Single(results, result => result.Succeeded);
        Assert.All(results.Where(result => !result.Succeeded), result => Assert.Equal("sprint_already_active", result.Code));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.TaskSprints WHERE ProductId=@Id AND Status='active'", new { product.Id }));
    }

    [Fact]
    public async Task Completing_keeps_the_tasks_and_writes_the_history()
    {
        var (product, sprintId, open, done) = await ActiveSprintAsync();

        Ok(await _tasks.Sprints.CompleteSprintAsync(sprintId, null, product.OwnerUserId));

        var history = Ok(await _tasks.Analytics.GetHistoryAsync(product.Id, product.OwnerUserId, 1, 10));
        var closed = Assert.Single(history.Items);
        Assert.Equal(
            (8L, 5L, 2, 1, 1, true),
            (closed.PlannedStoryPoints, closed.CompletedStoryPoints, closed.TotalTasks, closed.CompletedTasks, closed.IncompleteTasks, closed.HistoryAvailable));
        Assert.Equal(5.0, history.AverageVelocity);
        Assert.Equal([sprintId], Ok(await _tasks.Details.GetTaskAsync(open, product.OwnerUserId)).SprintIds);
        await using var connection = await test.OpenAsync();
        var frozen = (await connection.QueryAsync<(int TaskId, bool IsCompleted, string MembershipIdsJson)>(
            """
            SELECT TaskId,IsCompleted,MembershipIdsJson
            FROM dbo.SprintClosureTasks
            WHERE SprintId=@sprintId
            ORDER BY TaskId
            """, new { sprintId })).ToArray();
        Assert.Equal([(open, false), (done, true)], frozen.Select(row => (row.TaskId, row.IsCompleted)).Order());
        Assert.All(frozen, row => Assert.StartsWith("[", row.MembershipIdsJson));
        Assert.Equal(OperationErrorType.Conflict, (await _tasks.Sprints.CompleteSprintAsync(sprintId, null, product.OwnerUserId)).ErrorType);

        var analytics = Ok(await _tasks.Analytics.GetAnalyticsAsync(sprintId, product.OwnerUserId));
        Assert.Equal((8L, true), (analytics.CommittedStoryPoints, analytics.HistoryAvailable));
        Assert.Equal(5L, analytics.Closure!.CompletedStoryPoints);
        Assert.Equal((3L, 5L), (analytics.Daily[^1].RemainingStoryPoints, analytics.Daily[^1].CompletedStoryPoints));
    }

    [Fact]
    public async Task Completing_moves_the_open_tasks_once_even_when_the_request_is_repeated()
    {
        var (product, sprintId, open, done) = await ActiveSprintAsync();
        var next = await _tasks.CreateSprintAsync(product, "Next", startsInDays: 14);
        var request = await CompletionAsync(product, sprintId, "sprint", next, open, done);

        Ok(await _tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId));
        Ok(await _tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId));

        Assert.Equal([next], Ok(await _tasks.Details.GetTaskAsync(open, product.OwnerUserId)).SprintIds);
        Assert.Equal([sprintId], Ok(await _tasks.Details.GetTaskAsync(done, product.OwnerUserId)).SprintIds);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.SprintClosures WHERE SprintId=@sprintId", new { sprintId }));
        request.UnfinishedDisposition = "backlog";
        request.TargetSprintId = null;
        Assert.Equal(OperationErrorType.Conflict, (await _tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId)).ErrorType);
    }

    [Fact]
    public async Task Completing_sends_the_open_tasks_to_the_backlog()
    {
        var (product, sprintId, open, done) = await ActiveSprintAsync();

        Ok(await _tasks.Sprints.CompleteSprintAsync(sprintId, await CompletionAsync(product, sprintId, "backlog", null, open, done), product.OwnerUserId));

        Assert.Empty(Ok(await _tasks.Details.GetTaskAsync(open, product.OwnerUserId)).SprintIds);
        Assert.Equal(sprintId, await test.Data.ScalarAsync<int>("SELECT BacklogSourceSprintId FROM dbo.Tasks WHERE Id=@open", new { open }));
    }

    [Fact]
    public async Task Two_completions_with_the_same_key_close_the_sprint_once()
    {
        var (product, sprintId, open, done) = await ActiveSprintAsync();
        var request = await CompletionAsync(product, sprintId, "backlog", null, open, done);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => _tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId))));

        Assert.All(results, Ok);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.SprintCompletionRequests WHERE SprintId=@sprintId", new { sprintId }));
    }

    [Fact]
    public async Task A_changed_scope_stops_the_completion()
    {
        var (product, sprintId, open, done) = await ActiveSprintAsync();
        var request = await CompletionAsync(product, sprintId, "backlog", null, open, done);
        await _tasks.CreateTaskAsync(product, "added late", late => late.SprintIds = [sprintId]);

        Assert.Equal(OperationErrorType.Conflict, (await _tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId)).ErrorType);
        Assert.Equal("active", (await SprintAsync(product, sprintId)).Status);
    }

    // Separate runs: once released, the two statements would wait for each other's row.
    [Theory]
    [InlineData("INSERT INTO dbo.TaskSprintAssignments(TaskId,SprintId,AddedAt,AddedBy,IsDeleted) VALUES(@outside,@sprintId,SYSUTCDATETIME(),1,0)", 3)]
    [InlineData("UPDATE dbo.Tasks SET StoryPoints=100 WHERE Id=@open", 2)]
    public async Task No_task_joins_or_changes_while_a_sprint_is_being_closed(string statement, int tasksAfterwards)
    {
        var (product, sprintId, open, _) = await ActiveSprintAsync();
        var outside = await _tasks.CreateTaskAsync(product, "outside");
        await using var closing = await test.OpenAsync();
        await using var tx = await closing.BeginLockingTransactionAsync();
        await SprintPlanningStore.LockProductAsync(tx, product.Id);
        var d = test.Database.Dialect;
        await closing.ExecuteScalarAsync<int>($"SELECT Id FROM dbo.TaskSprints{d.Hint("UPDLOCK,HOLDLOCK")} WHERE Id=@sprintId{d.ForUpdate()}", new { sprintId }, tx);
        var scope = await SprintPlanningStore.LoadScopeAsync(closing, tx, product.Id, sprintId);
        Assert.Equal(2, scope.Length);

        var write = Task.Run(() => test.Data.ExecuteAsync(statement, new { outside, sprintId, open }));
        await Task.Delay(400);
        Assert.False(write.IsCompleted);
        Assert.Equal(
            scope.Select(task => (task.Id, task.StoryPoints)),
            (await SprintPlanningStore.LoadScopeAsync(closing, tx, product.Id, sprintId)).Select(task => (task.Id, task.StoryPoints)));

        await tx.CommitAsync();
        await write;
        Assert.Equal(tasksAfterwards, (await ReadScopeAsync(product, sprintId)).Length);
    }

    [Fact]
    public async Task The_daily_snapshot_follows_the_scope()
    {
        var (product, sprintId, open, _) = await ActiveSprintAsync();
        await _tasks.CreateTaskAsync(product, "added", request =>
        {
            request.SprintIds = [sprintId];
            request.StoryPoints = 2;
        });
        Ok(await _tasks.SprintAssignments.UpdateTaskSprintsAsync(open, product.OwnerUserId, new() { SprintIds = [], ExpectedSprintRevision = 0 }));

        await _tasks.Analytics.CaptureActiveAsync(default);
        await _tasks.Analytics.CaptureActiveAsync(default);

        var day = Assert.Single(Ok(await _tasks.Analytics.GetAnalyticsAsync(sprintId, product.OwnerUserId)).Daily);
        Assert.Equal((2L, 5L), (day.RemainingStoryPoints, day.CompletedStoryPoints));
        Assert.Equal((2L, 3L, 1, 1), (day.AddedStoryPoints, day.RemovedStoryPoints, day.AddedTasks, day.RemovedTasks));
    }

    [Fact]
    public async Task Sprint_membership_changes_only_at_the_expected_revision()
    {
        var product = await test.Data.ProductAsync();
        var foreign = await _tasks.CreateSprintAsync(await test.Data.ProductAsync());
        var (a, b) = (await _tasks.CreateSprintAsync(product, "A"), await _tasks.CreateSprintAsync(product, "B"));
        var taskId = await _tasks.CreateTaskAsync(product, "task", request => request.SprintIds = [a]);
        var user = product.OwnerUserId;

        Ok(await _tasks.SprintAssignments.UpdateTaskSprintsAsync(taskId, user, new() { SprintIds = [b], ExpectedSprintRevision = 0 }));
        Assert.Equal(
            OperationErrorType.Conflict,
            (await _tasks.SprintAssignments.UpdateTaskSprintsAsync(taskId, user, new() { SprintIds = [a], ExpectedSprintRevision = 0 })).ErrorType);
        Assert.False((await _tasks.SprintAssignments.UpdateTaskSprintsAsync(taskId, user, new() { SprintIds = [foreign], ExpectedSprintRevision = 1 })).Succeeded);
        Assert.Equal([b], Ok(await _tasks.Details.GetTaskAsync(taskId, user)).SprintIds);

        var results = await Task.WhenAll(new[] { a, b, a, b }.Select(id =>
            Task.Run(() => _tasks.SprintAssignments.UpdateTaskSprintsAsync(taskId, user, new() { SprintIds = [id], ExpectedSprintRevision = 1 }))));
        Assert.True(results.Count(result => result.Succeeded) >= 1);
        Assert.Single(Ok(await _tasks.Details.GetTaskAsync(taskId, user)).SprintIds);
        Assert.Contains(Ok(await _tasks.History.GetHistoryAsync(taskId, user)), entry => entry.OldValue == "A" && entry.NewValue == "B");
    }

    [Fact]
    public async Task Two_workers_never_send_the_same_event()
    {
        await SprintEventOutbox.DrainAsync(test.Database, new EventLog(), default);
        var product = await test.Data.ProductAsync();
        var sprintId = await _tasks.CreateSprintAsync(product);
        await using (var connection = await test.OpenAsync())
        await using (var tx = await connection.BeginTransactionAsync())
        {
            for (var i = 0; i < 60; i++)
                await SprintEventOutbox.EnqueueAsync(connection, tx, sprintId, product.Id, "Event" + i);
            await tx.CommitAsync();
        }

        var log = new EventLog();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => SprintEventOutbox.DrainAsync(test.Database, log, default))));
        await SprintEventOutbox.DrainAsync(test.Database, log, default);

        Assert.Equal(60, log.Names.Count);
        Assert.Equal(60, log.Names.Distinct().Count());
        Assert.Equal(
            0,
            await test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.SprintEventOutbox WHERE SprintId=@sprintId AND DeliveredAtUtc IS NULL", new { sprintId }));
    }

    [Fact]
    public async Task Moving_open_tasks_works_with_the_version_check_on()
    {
        var configuration = test.ConfigurationWith((TaskConcurrency.Flag, "true"));
        var tasks = new TaskServices(configuration);
        var (product, sprintId, open, done) = await ActiveSprintAsync();
        await test.Data.ExecuteAsync("UPDATE dbo.TaskConcurrencyPolicyV1 SET Enforced=1 WHERE Id=1");
        try
        {
            var request = await CompletionAsync(product, sprintId, "backlog", null, open, done, tasks);
            var stale = request.ExpectedTaskRevisions![0].Revision;
            request.ExpectedTaskRevisions[0].Revision = "0x0000000000000001";
            Assert.Equal(OperationErrorType.Conflict, (await tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId)).ErrorType);
            request.ExpectedTaskRevisions[0].Revision = stale;
            Ok(await tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId));
        }
        finally
        {
            await test.Data.ExecuteAsync("UPDATE dbo.TaskConcurrencyPolicyV1 SET Enforced=0 WHERE Id=1");
        }
        Assert.Empty(Ok(await _tasks.Details.GetTaskAsync(open, product.OwnerUserId)).SprintIds);
    }

    [Fact]
    public async Task Open_tasks_never_move_into_a_sprint_that_is_being_closed()
    {
        var (product, sprintId, open, done) = await ActiveSprintAsync();
        var next = await _tasks.CreateSprintAsync(product, "Next", startsInDays: 14);
        var request = await CompletionAsync(product, sprintId, "sprint", next, open, done);

        var result = await test.WaitsForAsync(CloseSprint(next), () => _tasks.Sprints.CompleteSprintAsync(sprintId, request, product.OwnerUserId));

        Assert.False(result.Succeeded);
        Assert.Equal([sprintId], Ok(await _tasks.Details.GetTaskAsync(open, product.OwnerUserId)).SprintIds);
        Assert.Equal("active", (await SprintAsync(product, sprintId)).Status);
    }

    [Fact]
    public async Task Only_one_of_many_parallel_schedules_of_the_same_revision_wins()
    {
        var product = await test.Data.ProductAsync();
        var sprintId = await _tasks.CreateSprintAsync(product);
        var before = await SprintAsync(product, sprintId);

        var results = await Concurrency.TogetherAsync(6, i => _tasks.Sprints.UpdateScheduleAsync(sprintId, Schedule(before, days: i + 1), product.OwnerUserId));

        var winner = Assert.Single(results, result => result.Succeeded);
        Assert.All(results.Where(result => !result.Succeeded), result => Assert.Equal("sprint_state_conflict", result.Code));
        var after = await SprintAsync(product, sprintId);
        Assert.Equal((before.SprintRevision + 1, winner.Value!.EndDate), (after.SprintRevision, after.EndDate));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.SprintScheduleAudit WHERE SprintId=@sprintId", new { sprintId }));
    }

    [Fact]
    public async Task A_sprint_that_is_being_closed_is_not_rescheduled()
    {
        var (product, sprintId, _, _) = await ActiveSprintAsync();
        var before = await SprintAsync(product, sprintId);

        var result = await test.WaitsForAsync(CloseSprint(sprintId), () => _tasks.Sprints.UpdateScheduleAsync(sprintId, Schedule(before, days: 5), product.OwnerUserId));

        Assert.Equal("sprint_state_conflict", result.Code);
    }

    [Fact]
    public async Task Parallel_snapshots_write_one_row_and_none_for_a_sprint_that_is_being_closed()
    {
        var (_, open, _, _) = await ActiveSprintAsync();
        var (_, closing, _, _) = await ActiveSprintAsync();
        Task<int> SnapshotsAsync(int sprintId)
            => test.Data.ScalarAsync<int>("SELECT CAST(COUNT(*) AS int) FROM dbo.SprintDailySnapshots WHERE SprintId=@sprintId", new { sprintId });
        var before = await SnapshotsAsync(closing);

        await test.WaitsForAsync(CloseSprint(closing), () => Concurrency.TogetherAsync(4, async _ =>
        {
            await _tasks.Analytics.CaptureActiveAsync(default);
            return true;
        }));

        Assert.Equal(1, await SnapshotsAsync(open));
        Assert.Equal(before, await SnapshotsAsync(closing));
    }

    private static Func<DbConnection, DbTransaction, Task> CloseSprint(int sprintId) => (connection, transaction) =>
        connection.ExecuteAsync("UPDATE dbo.TaskSprints SET Status='completed' WHERE Id=@sprintId", new { sprintId }, transaction);

    private static UpdateSprintScheduleRequest Schedule(TaskSprintDto sprint, int days)
    {
        var start = DateOnly.FromDateTime(TurkeyTime.Now.Date);
        return new() { StartDate = start, EndDate = start.AddDays(days), ExpectedSprintRevision = sprint.SprintRevision };
    }

    /// <summary>An active sprint with an open task of 3 points and a finished one of 5.</summary>
    private async Task<(TestProduct Product, int SprintId, int Open, int Done)> ActiveSprintAsync()
    {
        var product = await test.Data.ProductAsync();
        var sprintId = await _tasks.CreateSprintAsync(product);
        var open = await _tasks.CreateTaskAsync(product, "open", request =>
        {
            request.SprintIds = [sprintId];
            request.StoryPoints = 3;
        });
        var done = await _tasks.CreateTaskAsync(product, "done", request =>
        {
            request.SprintIds = [sprintId];
            request.StoryPoints = 5;
            request.ProductColumnId = product.DoneColumnId;
        });
        Ok(await _tasks.Sprints.ActivateSprintAsync(sprintId, product.OwnerUserId));
        return (product, sprintId, open, done);
    }

    private async Task<CompleteSprintRequest> CompletionAsync(TestProduct product, int sprintId, string disposition, int? target, int open, int done, TaskServices? services = null)
    {
        var revisions = new List<SprintTaskRevision>();
        foreach (var id in new[] { open, done })
        {
            var task = Ok(await (services ?? _tasks).Details.GetTaskAsync(id, product.OwnerUserId));
            revisions.Add(new() { TaskId = id, SprintRevision = task.SprintRevision, Revision = task.Revision });
        }
        return new()
        {
            UnfinishedDisposition = disposition,
            TargetSprintId = target,
            ExpectedSprintRevision = (await SprintAsync(product, sprintId)).SprintRevision,
            ExpectedTaskRevisions = revisions,
            IdempotencyKey = Guid.NewGuid().ToString()
        };
    }

    private async Task<TaskSprintDto> SprintAsync(TestProduct product, int sprintId)
        => Ok(await _tasks.SprintQueries.GetSprintsAsync(product.Id, 1, 50, product.OwnerUserId)).Items.Single(sprint => sprint.Id == sprintId);

    private async Task<SprintPlanningStore.ScopeTask[]> ReadScopeAsync(TestProduct product, int sprintId)
    {
        await using var connection = await test.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        return await SprintPlanningStore.LoadScopeAsync(connection, tx, product.Id, sprintId);
    }
}
