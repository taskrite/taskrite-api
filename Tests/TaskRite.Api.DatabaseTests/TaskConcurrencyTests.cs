using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Tasks;
using static TaskRite.Api.DatabaseTests.TaskServices;

namespace TaskRite.Api.DatabaseTests;

/// <summary>The version check of tasks, with the guards of the database switched on for the length of each test.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class TaskConcurrencyTests(TestDatabase test) : IAsyncLifetime
{
    private const int UnarmedWrite = 51045;

    private readonly TaskServices _tasks = new(test.ConfigurationWith((TaskConcurrency.Flag, "true")));

    public Task InitializeAsync() => test.Data.ExecuteAsync("UPDATE dbo.TaskConcurrencyPolicyV1 SET Enforced=1 WHERE Id=1");
    public Task DisposeAsync() => test.Data.ExecuteAsync("UPDATE dbo.TaskConcurrencyPolicyV1 SET Enforced=0 WHERE Id=1");

    [Fact]
    public async Task A_current_version_is_accepted_and_replaced_by_a_new_one()
    {
        var (product, taskId, revision) = await NewTaskAsync();

        Ok(await _tasks.Fields.UpdateColumnAsync(taskId, product.OwnerUserId, new() { ProductColumnId = product.DoneColumnId, ExpectedRevision = revision }));

        var next = await RevisionAsync(taskId, product.OwnerUserId);
        Assert.Matches("^0x[0-9A-F]{16}$", next);
        Assert.NotEqual(revision, next);
        Assert.Equal(product.DoneColumnId, await test.Data.ScalarAsync<int>("SELECT ProductColumnId FROM dbo.Tasks WHERE Id=@taskId", new { taskId }));
    }

    [Fact]
    public async Task A_stale_or_missing_version_is_refused_by_every_writer()
    {
        var (product, taskId, stale) = await NewTaskAsync();
        var user = product.OwnerUserId;
        Ok(await _tasks.Commands.UpdateTaskAsync(taskId, Update(product, "renamed", stale), user));

        Assert.Equal("task_revision_conflict", (await _tasks.Commands.UpdateTaskAsync(taskId, Update(product, "again", stale), user)).Code);
        Assert.Equal(
            OperationErrorType.Conflict,
            (await _tasks.Fields.UpdateColumnAsync(taskId, user, new() { ProductColumnId = product.DoneColumnId, ExpectedRevision = stale })).ErrorType);
        Assert.Equal(OperationErrorType.Conflict, (await _tasks.Fields.UpdateAssigneeAsync(taskId, user, new() { AssigneeId = user, ExpectedRevision = stale })).ErrorType);
        Assert.Equal(OperationErrorType.Conflict, (await _tasks.Planning.UpdatePlanningAsync(taskId, user, new() { TaskType = "bug", ExpectedRevision = stale })).ErrorType);
        Assert.Equal(OperationErrorType.Conflict, (await _tasks.Commands.DeleteTaskAsync(taskId, user, stale)).ErrorType);
        Assert.Equal(OperationErrorType.PreconditionRequired, (await _tasks.Commands.UpdateTaskAsync(taskId, Update(product, "again", null), user)).ErrorType);
        Assert.Equal("renamed", await test.Data.ScalarAsync<string>("SELECT Title FROM dbo.Tasks WHERE Id=@taskId", new { taskId }));

        Ok(await _tasks.Commands.DeleteTaskAsync(taskId, user, await RevisionAsync(taskId, user)));
    }

    [Fact]
    public async Task The_database_refuses_a_write_without_a_version()
    {
        var (product, taskId, _) = await NewTaskAsync();
        var other = await _tasks.CreateTaskAsync(product, "other");
        await using var connection = await test.OpenAsync();

        await AssertRefusedAsync(connection, tx => connection.ExecuteAsync("UPDATE dbo.Tasks SET Title='x' WHERE Id=@taskId", new { taskId }, tx));
        await AssertRefusedAsync(connection, tx => connection.ExecuteAsync("DELETE FROM dbo.Tasks WHERE Id=@taskId", new { taskId }, tx));
        // The right to write one task does not cover another one.
        await AssertRefusedAsync(connection, async tx =>
        {
            await TaskConcurrency.AllowWriteAsync(connection, tx, taskId, await VersionAsync(connection, tx, taskId));
            await connection.ExecuteAsync("UPDATE dbo.Tasks SET Title='x' WHERE Id=@other", new { other }, tx);
        });
        // Nor a version that is no longer the stored one.
        await AssertRefusedAsync(connection, async tx =>
        {
            await TaskConcurrency.AllowWriteAsync(connection, tx, taskId, new byte[8]);
            await connection.ExecuteAsync("UPDATE dbo.Tasks SET Title='x' WHERE Id=@taskId", new { taskId }, tx);
        });
    }

    [Fact]
    public async Task The_right_to_write_ends_with_its_transaction()
    {
        var (_, taskId, _) = await NewTaskAsync();
        await using var connection = await test.OpenAsync();
        await using (var tx = await connection.BeginTransactionAsync())
        {
            await TaskConcurrency.AllowWriteAsync(connection, tx, taskId, await VersionAsync(connection, tx, taskId));
            await connection.ExecuteAsync("UPDATE dbo.Tasks SET Title='armed' WHERE Id=@taskId", new { taskId }, tx);
            await tx.CommitAsync();
        }

        await AssertRefusedAsync(connection, tx => connection.ExecuteAsync("UPDATE dbo.Tasks SET Title='x' WHERE Id=@taskId", new { taskId }, tx));
        Assert.Equal("armed", await test.Data.ScalarAsync<string>("SELECT Title FROM dbo.Tasks WHERE Id=@taskId", new { taskId }));
    }

    [Fact]
    public async Task Only_one_of_many_parallel_edits_of_the_same_version_wins()
    {
        var (product, taskId, revision) = await NewTaskAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => _tasks.Commands.UpdateTaskAsync(taskId, Update(product, "edit " + i, revision), product.OwnerUserId))));

        var winner = Assert.Single(Enumerable.Range(0, 8), i => results[i].Succeeded);
        Assert.All(results.Where(result => !result.Succeeded), result => Assert.Equal(OperationErrorType.Conflict, result.ErrorType));
        Assert.Equal("edit " + winner, await test.Data.ScalarAsync<string>("SELECT Title FROM dbo.Tasks WHERE Id=@taskId", new { taskId }));
    }

    [Fact]
    public async Task Only_one_of_many_parallel_assignments_and_plans_of_the_same_version_wins()
    {
        var (product, taskId, revision) = await NewTaskAsync();
        var members = new[] { await test.Data.NewMemberAsync(product.Id), await test.Data.NewMemberAsync(product.Id), await test.Data.NewMemberAsync(product.Id) };

        async Task<OperationErrorType?> AssignAsync(int i)
            => ErrorOf(await _tasks.Fields.UpdateAssigneeAsync(taskId, product.OwnerUserId, new() { AssigneeId = members[i], ExpectedRevision = revision }));
        async Task<OperationErrorType?> PlanAsync(int minutes)
            => ErrorOf(await _tasks.Planning.UpdatePlanningAsync(
                taskId,
                product.OwnerUserId,
                new() { TaskType = "bug", OriginalEstimateMinutes = minutes, ExpectedRevision = revision }));
        static OperationErrorType? ErrorOf<T>(OperationResult<T> result) => result.Succeeded ? null : result.ErrorType;

        var errors = await Concurrency.TogetherAsync(6, i => i < 3 ? AssignAsync(i) : PlanAsync(i));

        var winner = Assert.Single(Enumerable.Range(0, 6), i => errors[i] == null);
        Assert.Equal(5, errors.Count(error => error == OperationErrorType.Conflict));
        var task = Ok(await _tasks.Details.GetTaskAsync(taskId, product.OwnerUserId));
        Assert.Equal(winner < 3 ? (members[winner], (int?)null) : (null, winner), (task.AssigneeId, task.OriginalEstimateMinutes));
    }

    [Fact]
    public async Task A_second_editor_waits_for_the_first_and_then_sees_the_conflict()
    {
        var (product, taskId, revision) = await NewTaskAsync();
        await using var first = await test.OpenAsync();
        await using var tx = await first.BeginLockingTransactionAsync();
        await TaskConcurrency.ArmAsync(Enabled, first, tx, taskId, product.OwnerUserId, revision);

        var second = Task.Run(() => _tasks.Commands.UpdateTaskAsync(taskId, Update(product, "second", revision), product.OwnerUserId));
        await Task.Delay(300);
        Assert.False(second.IsCompleted);
        await first.ExecuteAsync("UPDATE dbo.Tasks SET Title='first' WHERE Id=@taskId", new { taskId }, tx);
        await tx.CommitAsync();

        Assert.Equal("task_revision_conflict", (await second).Code);
        Assert.Equal("first", await test.Data.ScalarAsync<string>("SELECT Title FROM dbo.Tasks WHERE Id=@taskId", new { taskId }));
    }

    [Fact]
    public async Task Access_cannot_be_withdrawn_between_the_check_and_the_commit()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await _tasks.CreateTaskAsync(product, "own task", request => request.AssigneeId = member);
        var revision = await RevisionAsync(taskId, member);
        await using var editor = await test.OpenAsync();
        await using var tx = await editor.BeginLockingTransactionAsync();
        await TaskConcurrency.ArmAsync(Enabled, editor, tx, taskId, member, revision);

        var removal = Task.Run(() => test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@member", new { product.Id, member }));
        await Task.Delay(300);
        Assert.False(removal.IsCompleted);
        await editor.ExecuteAsync("UPDATE dbo.Tasks SET Title='before the removal' WHERE Id=@taskId", new { taskId }, tx);
        await tx.CommitAsync();
        await removal;

        var refused = await _tasks.Fields.UpdateColumnAsync(
            taskId,
            member,
            new() { ProductColumnId = product.DoneColumnId, ExpectedRevision = await RevisionAsync(taskId, product.OwnerUserId) });
        Assert.Equal(OperationErrorType.Forbidden, refused.ErrorType);
    }

    [Fact]
    public async Task Sprint_membership_follows_the_same_rule()
    {
        var (product, taskId, revision) = await NewTaskAsync();
        var sprintId = await _tasks.CreateSprintAsync(product);
        await using var connection = await test.OpenAsync();
        await AssertRefusedAsync(connection, tx => connection.ExecuteAsync(
            """
            INSERT INTO dbo.TaskSprintAssignments(TaskId,SprintId,AddedAt,AddedBy,IsDeleted)
            VALUES(@taskId,@sprintId,SYSUTCDATETIME(),1,0)
            """, new { taskId, sprintId }, tx));

        Ok(await _tasks.SprintAssignments.UpdateTaskSprintsAsync(
            taskId,
            product.OwnerUserId,
            new() { SprintIds = [sprintId], ExpectedRevision = revision, ExpectedSprintRevision = 0 }));

        Assert.Equal(sprintId, Assert.Single(Ok(await _tasks.Details.GetTaskAsync(taskId, product.OwnerUserId)).SprintIds!));
        Assert.Equal(OperationErrorType.Conflict, (await _tasks.SprintAssignments.UpdateTaskSprintsAsync(taskId, product.OwnerUserId,
            new() { SprintIds = [], ExpectedRevision = revision, ExpectedSprintRevision = 1 })).ErrorType);
    }

    [Fact]
    public async Task The_check_fails_when_a_guard_is_disabled_or_the_policy_is_off()
    {
        await using var connection = await test.OpenAsync();
        Assert.True(await TaskConcurrency.CheckSchemaAsync(connection));
        foreach (var (table, trigger) in new[]
        {
            ("Tasks", "TR_Tasks_CAS_CreateV1"),
            ("Tasks", test.IsPostgreSql ? "TR_Tasks_CAS_UpdateV1" : "TR_Tasks_CAS_WriteV1"),
            ("TaskSprintAssignments", test.IsPostgreSql ? "TR_TaskSprintAssignments_CAS_InsertV1" : "TR_TaskSprintAssignments_CAS_V1")
        })
        {
            await using var tx = await connection.BeginTransactionAsync();
            await connection.ExecuteAsync($"ALTER TABLE dbo.{table} DISABLE TRIGGER {trigger}", transaction: tx);
            Assert.False(await TaskConcurrency.CheckSchemaAsync(connection, tx: tx));
            await tx.RollbackAsync();
        }

        await DisposeAsync();
        Assert.False(await TaskConcurrency.CheckSchemaAsync(connection));
        var (product, taskId) = await NewUncheckedTaskAsync();
        Assert.Equal(OperationErrorType.ServiceUnavailable, (await _tasks.Fields.UpdateColumnAsync(taskId, product.OwnerUserId,
            new() { ProductColumnId = product.DoneColumnId, ExpectedRevision = "0x0000000000000001" })).ErrorType);
    }

    private Microsoft.Extensions.Configuration.IConfiguration Enabled => test.ConfigurationWith((TaskConcurrency.Flag, "true"));

    private async Task<(TestProduct Product, int TaskId, string Revision)> NewTaskAsync()
    {
        var product = await test.Data.ProductAsync();
        var taskId = await _tasks.CreateTaskAsync(product, "task");
        return (product, taskId, await RevisionAsync(taskId, product.OwnerUserId));
    }

    private async Task<(TestProduct Product, int TaskId)> NewUncheckedTaskAsync()
    {
        var product = await test.Data.ProductAsync();
        return (product, await test.Data.TaskAsync(product));
    }

    private async Task<string> RevisionAsync(int taskId, int userId) => Ok(await _tasks.Details.GetTaskAsync(taskId, userId)).Revision!;

    private static UpdateTaskRequest Update(TestProduct product, string title, string? revision)
        => new() { Title = title, ProductColumnId = product.TodoColumnId, Priority = "medium", ExpectedRevision = revision };

    private static async Task<byte[]> VersionAsync(DbConnection connection, DbTransaction tx, int taskId)
        => (await connection.ExecuteScalarAsync<byte[]>("SELECT ConcurrencyVersion FROM dbo.Tasks WHERE Id=@taskId", new { taskId }, tx))!;

    private static async Task AssertRefusedAsync(DbConnection connection, Func<DbTransaction, Task> write)
    {
        await using var tx = await connection.BeginTransactionAsync();
        var error = await Assert.ThrowsAnyAsync<DbException>(() => write(tx));
        Assert.True(error.HasTaskRiteCode(UnarmedWrite), error.Message);
        await TaskConcurrency.RollbackAsync(tx);
    }
}
