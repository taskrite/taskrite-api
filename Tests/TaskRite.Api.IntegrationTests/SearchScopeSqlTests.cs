using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class SearchScopeSqlTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Search_and_pagination_exclude_foreign_records_and_recheck_committed_revocation()
    {
        await using var d = await MobileTaskManagementFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        await c.ExecuteAsync("UPDATE Tasks SET Title='SEARCH_CANARY_A' WHERE Id=@id", new { id = d.ExistingTaskId });
        var column = await c.ExecuteScalarAsync<int>(
            "SELECT TOP(1) Id FROM ProductColumns WHERE ProductId=@p AND IsDeleted=0 ORDER BY Id",
            new { p = d.ProductBId });
        var foreign = await c.ExecuteScalarAsync<int>("""
            INSERT Tasks(ProductId,Title,Description,ProductColumnId,Priority,Assignee,Tags,CreatedAt,UpdatedAt,CreatedBy,UpdatedBy,
                IsDeleted)
            VALUES(@p,'SEARCH_CANARY_B','Synthetic',@column,'medium','Synthetic','[]',GETDATE(),GETDATE(),@u,@u,0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { p = d.ProductBId, u = d.OutsiderUserId, column });
        try
        {
            var service = new TaskListQueryService(sql.Configuration, NullLogger<TaskListQueryService>.Instance);
            foreach (var user in new[] { d.UserAId, d.UserBId })
            {
                var result = await service.SearchTasksAsync(d.ProductAId, "SEARCH_CANARY", 50, user);
                Assert.True(result.Succeeded);
                Assert.Equal(d.ExistingTaskId, Assert.Single(result.Value!).Id);
                var page = await service.GetSummaryAsync(d.ProductAId, false, null, 1, 1, user);
                Assert.True(page.Succeeded);
                Assert.Equal(1, page.Value!.TotalCount);
                Assert.Equal(d.ExistingTaskId, Assert.Single(page.Value.Items).Id);
                Assert.False((await service.SearchTasksAsync(d.ProductBId, "SEARCH_CANARY", 50, user)).Succeeded);
            }
            Assert.False((await service.SearchTasksAsync(d.ProductAId, "SEARCH_CANARY", 50, d.OutsiderUserId)).Succeeded);
            await c.ExecuteAsync(
                "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.UserBId });
            Assert.False((await service.SearchTasksAsync(d.ProductAId, "SEARCH_CANARY", 50, d.UserBId)).Succeeded);
            Assert.False((await service.GetSummaryAsync(d.ProductAId, false, null, 1, 1, d.UserBId)).Succeeded);
        }
        finally
        {
            await c.ExecuteAsync("DELETE Tasks WHERE Id=@foreign", new { foreign });
        }
    }
}
