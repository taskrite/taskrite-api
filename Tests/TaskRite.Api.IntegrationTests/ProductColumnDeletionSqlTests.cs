using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Infrastructure.ProductColumns;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>Deleting a board column takes its tasks to another column or leaves everything as it was.</summary>
public sealed class ProductColumnDeletionSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly ProductColumnRepository _columns = new(fixture.Configuration, NullLogger<ProductColumnRepository>.Instance);

    [Fact]
    public async Task Tasks_move_to_the_end_of_the_destination_with_history_and_completion_date()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var first = await InsertTaskAsync(sql, data, data.TodoColumnId);
        var second = await InsertTaskAsync(sql, data, data.TodoColumnId);
        var done = await InsertTaskAsync(sql, data, data.DoneColumnId);
        await RankAsync(sql, data, (second, 1), (first, 2), (data.ExistingTaskId, 3), (done, 5));

        var outcome = await _columns.DeleteAsync(data.TodoColumnId, data.ProductAId, data.DoneColumnId, data.UserAId);

        Assert.Equal(ProductColumnDeleteStatus.Deleted, outcome.Status);
        Assert.Equal(data.DoneColumnId, outcome.Deletion!.DestinationColumnId);
        Assert.Equal([second, first, data.ExistingTaskId], outcome.Deletion.AffectedTaskIds);
        Assert.True(await IsColumnDeletedAsync(sql, data.TodoColumnId));
        Assert.Equal([done, second, first, data.ExistingTaskId], await sql.QueryAsync<int>(
            "SELECT TaskId FROM dbo.TaskOrderRanks WHERE ProductId=@product AND Scope='board' ORDER BY [Rank]",
            new { product = data.ProductAId }));
        foreach (var task in new[] { first, second, data.ExistingTaskId })
        {
            var moved = await ReadAsync(sql, task);
            Assert.Equal(data.DoneColumnId, moved.ProductColumnId);
            Assert.NotNull(moved.CompletionAt);
            var history = await sql.QuerySingleAsync<(string Old, string New, int Actor)>(
                """
                SELECT Old_Value, New_Value, Actor_User_ID
                FROM dbo.Task_History
                WHERE Task_ID=@task AND Field_Changed='ProductColumn'
                """, new { task });
            Assert.Equal(("Todo", "Done", data.UserAId), history);
        }
    }

    [Fact]
    public async Task Completed_tasks_keep_their_date_in_another_done_column_and_lose_it_in_an_open_one()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var completedAt = new DateTime(2026, 1, 2, 10, 0, 0);
        var task = await InsertTaskAsync(sql, data, data.DoneColumnId);
        await sql.ExecuteAsync("UPDATE dbo.Tasks SET CompletionAt=@completedAt WHERE Id=@task", new { completedAt, task });
        var archive = await _columns.CreateAsync(
            new() { ProductId = data.ProductAId, ColumnName = "archive", ColumnLabel = "Archive" },
            "done",
            data.UserAId);
        try
        {
            await _columns.DeleteAsync(data.DoneColumnId, data.ProductAId, archive.Id, data.UserAId);
            Assert.Equal(completedAt, (await ReadAsync(sql, task)).CompletionAt);

            await _columns.DeleteAsync(archive.Id, data.ProductAId, data.TodoColumnId, data.UserAId);
            Assert.Null((await ReadAsync(sql, task)).CompletionAt);
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE dbo.Task_History
                WHERE Task_ID=@task;
                DELETE dbo.Tasks
                WHERE Id=@task;
                DELETE dbo.ProductColumns
                WHERE Id=@Id
                """, new { task, archive.Id });
        }
    }

    [Fact]
    public async Task Refused_deletions_change_nothing()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var foreign = await sql.QuerySingleAsync<int>(
            "SELECT Id FROM dbo.ProductColumns WHERE ProductId=@product",
            new { product = data.ProductBId });
        async Task<ProductColumnDeleteStatus> Delete(int? destination, int user)
            => (await _columns.DeleteAsync(data.TodoColumnId, data.ProductAId, destination, user)).Status;

        Assert.Equal(ProductColumnDeleteStatus.DestinationRequired, await Delete(null, data.UserAId));
        Assert.Equal(ProductColumnDeleteStatus.DestinationInvalid, await Delete(data.TodoColumnId, data.UserAId));
        Assert.Equal(ProductColumnDeleteStatus.DestinationInvalid, await Delete(foreign, data.UserAId));
        // A member who may not edit the task cannot move it by deleting its column.
        Assert.Equal(ProductColumnDeleteStatus.Denied, await Delete(data.DoneColumnId, data.UserBId));
        Assert.Equal(ProductColumnDeleteStatus.Denied, await Delete(data.DoneColumnId, data.OutsiderUserId));

        Assert.False(await IsColumnDeletedAsync(sql, data.TodoColumnId));
        Assert.Equal(data.TodoColumnId, (await ReadAsync(sql, data.ExistingTaskId)).ProductColumnId);
    }

    [Fact]
    public async Task An_empty_column_needs_no_destination_and_a_deleted_one_cannot_be_a_destination()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();

        var outcome = await _columns.DeleteAsync(data.DoneColumnId, data.ProductAId, null, data.UserAId);

        Assert.Equal(ProductColumnDeleteStatus.Deleted, outcome.Status);
        Assert.Null(outcome.Deletion!.DestinationColumnId);
        Assert.Empty(outcome.Deletion.AffectedTaskIds);
        Assert.True(await IsColumnDeletedAsync(sql, data.DoneColumnId));
        Assert.Equal(ProductColumnDeleteStatus.DestinationInvalid,
            (await _columns.DeleteAsync(data.TodoColumnId, data.ProductAId, data.DoneColumnId, data.UserAId)).Status);
    }

    private static Task<int> InsertTaskAsync(SqlConnection sql, MobileTaskManagementFixture data, int column)
        => sql.ExecuteScalarAsync<int>("""
            INSERT dbo.Tasks(ProductId,Title,Description,ProductColumnId,Priority,Assignee,AssigneeId,AssigneePrincipalId,Tags,
                CreatedAt,UpdatedAt,CreatedBy,UpdatedBy,IsDeleted)
            VALUES(@product,'Synthetic','',@column,'medium','Synthetic',@user,@principal,'[]',GETDATE(),GETDATE(),@user,@user,0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { product = data.ProductAId, column, user = data.UserAId, principal = data.UserAPrincipalId });

    private static async Task RankAsync(SqlConnection sql, MobileTaskManagementFixture data, params (int Task, int Rank)[] ranks)
    {
        foreach (var (task, rank) in ranks)
            await sql.ExecuteAsync("""
                INSERT dbo.TaskOrderRanks(TaskId,Scope,ProductId,[Rank])
                VALUES(@task,'board',@product,@rank)
                """, new { task, product = data.ProductAId, rank });
    }

    private static Task<bool> IsColumnDeletedAsync(SqlConnection sql, int id)
        => sql.ExecuteScalarAsync<bool>("SELECT IsDeleted FROM dbo.ProductColumns WHERE Id=@id", new { id });

    private static Task<TaskRow> ReadAsync(SqlConnection sql, int id)
        => sql.QuerySingleAsync<TaskRow>("SELECT ProductColumnId, CompletionAt FROM dbo.Tasks WHERE Id=@id", new { id });

    private sealed class TaskRow
    {
        public int ProductColumnId { get; set; }
        public DateTime? CompletionAt { get; set; }
    }
}
