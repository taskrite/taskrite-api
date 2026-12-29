using System.Diagnostics;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Existing native/DB identity gates remain mandatory. No dev/prod fallback.
public sealed class ProductSummaryIntegrationTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    public async Task Real_paged_projection_matches_legacy_ids_counts_and_retains_detail(int count)
    {
        await using var d = await MobileTaskManagementFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var added = new List<int>();
        try
        {
            for (var i = 1; i < count; i++)
                added.Add(await c.ExecuteScalarAsync<int>(@"
                INSERT INTO Tasks(ProductId,Title,Description,ProductColumnId,Priority,Assignee,AssigneeId,AssigneePrincipalId,Tags,
                    CreatedAt,UpdatedAt,CreatedBy,UpdatedBy,IsDeleted)
                VALUES(@Product,'Summary task',REPLICATE('D',4096),@Column,'medium','fixture',@User,@Principal,'[]',GETDATE(),
                    GETDATE(),@User,@User,0);
                SELECT CAST(SCOPE_IDENTITY() AS int);",
                    new { Product = d.ProductAId, Column = d.TodoColumnId, User = d.UserAId, Principal = d.UserAPrincipalId }));
            var service = new TaskListQueryService(sql.Configuration, NullLogger<TaskListQueryService>.Instance);
            var legacy = await service.GetTasksAsync(d.ProductAId, false, d.UserAId);
            Assert.True(legacy.Succeeded);
            Assert.Equal(count, legacy.Value!.Count);
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Observability:Sql:Enabled"] = "true" })
                .Build();
            using var observer = new SqlPerformanceObserver(new TaskRiteMetrics(), config);
            await observer.StartAsync(default);
            var ids = new List<int>();
            for (var page = 1; page <= Math.Ceiling(count / 250d); page++)
            {
                using var activity = new Activity("product-page").Start();
                OperationResult<TaskPagedResult<TaskSummaryDto>> result;
                using (observer.BeginRequest())
                    result = await service.GetSummaryAsync(d.ProductAId, false, null, page, 250, d.UserAId);
                Assert.True(result.Succeeded);
                Assert.Equal(5L, activity.GetTagItem("taskrite.sql.command.count"));
                Assert.Equal(count, result.Value!.TotalCount);
                Assert.All(result.Value.Items, t => Assert.InRange(t.DescriptionPreview.Length, 0, 512));
                ids.AddRange(result.Value.Items.Select(t => t.Id));
            }
            Assert.Equal(legacy.Value.Select(t => t.Id).Order(), ids.Order());
            Assert.False((await service.GetSummaryAsync(d.ProductAId, false, null, 1, 250, d.OutsiderUserId)).Succeeded);
            Assert.All(
                (await service.GetSummaryAsync(d.ProductBId, false, null, 1, 250, d.OutsiderUserId)).Value!.Items,
                t => Assert.Equal(d.ProductBId, t.ProductId));
            var detail = new TaskDetailQueryService(sql.Configuration, NullLogger<TaskDetailQueryService>.Instance);
            var full = await detail.GetTaskAsync(d.ExistingTaskId, d.UserAId);
            Assert.True(full.Succeeded);
            Assert.NotEmpty(full.Value!.Comments);
        }
        finally
        {
            if (added.Count > 0)
                await c.ExecuteAsync("DELETE FROM Tasks WHERE Id IN @ids", new { ids = added });
        }
    }

    [Fact]
    public async Task Workspace_product_snapshot_omits_foreign_ids_and_rechecks_membership()
    {
        await using var d = await MobileTaskManagementFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var account = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM Products WHERE ID=@id", new { id = d.ProductAId });
        var user = new User(d.UserAId);
        var service = new ProductCardSummaryService(sql.Configuration, user);
        var first = await service.ReadAsync(new(account, [d.ProductAId, d.ProductBId]), default);
        Assert.True(first.Succeeded);
        Assert.Equal(d.ProductAId, Assert.Single(first.Value!.Items).ProductId);
        var foreign = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM Products WHERE ID=@id", new { id = d.ProductBId });
        Assert.False((await service.ReadAsync(new(foreign, [d.ProductBId]), default)).Succeeded);
        await c.ExecuteAsync(
            "UPDATE AccountUsers SET IsDeleted=1 WHERE AccountId=@account AND UserId=@user",
            new { account, user = d.UserAId });
        Assert.False((await service.ReadAsync(new(account, [d.ProductAId]), default)).Succeeded);
    }

    private sealed class User(int id) : ICurrentUserService
    {
        public int UserId => id;
        public bool IsAuthenticated => true;
    }
}
