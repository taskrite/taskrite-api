using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>Every way to read a task tells the status and the label of its board column.</summary>
public sealed class TaskStatusSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Detail_lists_search_and_summary_carry_the_status_of_the_column()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var (product, user, task) = (data.ProductAId, data.UserAId, data.ExistingTaskId);
        var lists = new TaskListQueryService(fixture.Configuration, NullLogger<TaskListQueryService>.Instance);
        var details = new TaskDetailQueryService(fixture.Configuration, NullLogger<TaskDetailQueryService>.Instance);
        await sql.ExecuteAsync("UPDATE dbo.Tasks SET ProductColumnId=@DoneColumnId WHERE Id=@ExistingTaskId", data);
        var sprint = await sql.ExecuteScalarAsync<int>(
            """
            INSERT dbo.TaskSprints(ProductId,Name,Status,IsDeleted)
            VALUES(@product,'Synthetic sprint','planned',0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { product });
        try
        {
            AssertDone((await details.GetTaskAsync(task, user)).Value);
            AssertDone(Assert.Single((await lists.GetTasksAsync(product, currentSprintOnly: false, user)).Value!));
            AssertDone(Assert.Single((await lists.SearchTasksAsync(product, "existing", 10, user)).Value!));
            AssertDone(Assert.Single((await lists.GetSummaryAsync(product, currentSprintOnly: false, null, 1, 20, user)).Value!.Items));
            AssertDone(Assert.Single((await lists.GetTasksBySprintAsync(0, product, 1, 20, user)).Value!.Items));

            await sql.ExecuteAsync("""
                INSERT dbo.TaskSprintAssignments(TaskId,SprintId,AddedAt,AddedBy,IsDeleted)
                VALUES(@task,@sprint,SYSUTCDATETIME(),@user,0)
                """, new { task, sprint, user });
            AssertDone(Assert.Single((await lists.GetTasksBySprintAsync(sprint, product, 1, 20, user)).Value!.Items));

            var withRevisions = new ConfigurationBuilder().AddConfiguration(fixture.Configuration)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Tasks:GlobalConcurrency:Enabled"] = "true" }).Build();
            var revisedLists = new TaskListQueryService(withRevisions, NullLogger<TaskListQueryService>.Instance);
            Assert.NotNull(Assert.Single((await revisedLists.GetTasksBySprintAsync(sprint, product, 1, 20, user)).Value!.Items).Revision);
        }
        finally
        {
            await sql.ExecuteAsync(
                "DELETE dbo.TaskSprintAssignments WHERE SprintId=@sprint; DELETE dbo.TaskSprints WHERE Id=@sprint",
                new { sprint });
        }
    }

    [Fact]
    public async Task Only_those_who_may_edit_every_task_arrange_the_board_without_naming_a_moved_task()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var ordering = new TaskOrderingService(fixture.Configuration, NullLogger<TaskOrderingService>.Instance);
        var request = new ReorderTasksRequest
        {
            ProductId = data.ProductAId,
            Scope = TaskOrderScopes.Board,
            TaskIds = [data.ExistingTaskId]
        };
        await sql.ExecuteAsync(
            "UPDATE dbo.Products SET Manager_User_ID=@OutsiderUserId,Owner_User_ID=@OutsiderUserId WHERE ID=@ProductAId",
            data);
        Assert.False((await ordering.ReorderAsync(data.UserAId, request)).Succeeded);

        await sql.ExecuteAsync("UPDATE dbo.Products SET Manager_User_ID=@UserAId WHERE ID=@ProductAId", data);
        Assert.True((await ordering.ReorderAsync(data.UserAId, request)).Succeeded);
    }

    private static void AssertDone(TaskReadFieldsDto? task)
    {
        Assert.Equal("done", task?.Status);
        Assert.Equal("Done", task?.StatusLabel);
    }
}
