using Dapper;
using TaskRite.Api.Infrastructure.Authorization;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Uses only the existing attested, isolated SQL fixture. No application connection fallback.
public sealed class TaskBatchPermissionIntegrationTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(257)]
    public async Task Real_single_batch_and_previous_product_policy_agree_for_owned_foreign_deleted_and_revoked_rows(int n)
    {
        await using var d = await MobileTaskManagementFixture.CreateAsync(sql);
        await using var connection = await sql.OpenConnectionAsync();
        var added = new List<int>();
        var access = new WorkItemAccessService(sql.Configuration, null!);
        var deniedRole = 950000 + d.UserBId;
        await connection.ExecuteAsync("""
            INSERT ProductRoles(Id,[Key],[Name],SortOrder,IsActive)
            VALUES(@id,'fixture-observer','Synthetic denied role',999,1)
            """, new { id = deniedRole });
        try
        {
            for (var i = 0; i < n; i++)
                added.Add(await connection.ExecuteScalarAsync<int>(@"
                INSERT INTO dbo.Tasks(ProductId,Title,Description,ProductColumnId,Priority,Assignee,AssigneeId,AssigneePrincipalId,
                    Tags,CreatedAt,UpdatedAt,CreatedBy,UpdatedBy,IsDeleted)
                VALUES(@Product,'Batch task','fixture',@Column,'medium','fixture',@User,@Principal,'[]',GETDATE(),GETDATE(),@User,@User,0);
                SELECT CAST(SCOPE_IDENTITY() AS int);",
                                new { Product = d.ProductAId, Column = d.TodoColumnId, User = d.UserAId, Principal = d.UserAPrincipalId }));
            var inputs = added.Concat(added).Concat(new[] { 0, -1, int.MaxValue }).ToArray();
            var batch = await access.GetReadableTaskIdsAsync(d.ProductAId, d.UserBId, inputs);
            Assert.Equal(added.Order(), batch.Order());
            foreach (var id in added)
            {
                Assert.True(await TaskAccessPolicy.HasProductAccessAsync(connection, d.ProductAId, d.UserBId));
                Assert.True(await access.CanAccessTaskAsync(id, d.UserBId));
            }
            Assert.Empty(await access.GetReadableTaskIdsAsync(d.ProductBId, d.UserBId, inputs));
            Assert.Empty(await access.GetReadableTaskIdsAsync(d.ProductAId, d.OutsiderUserId, inputs));
            if (added.Count > 0)
            {
                await connection.ExecuteAsync("UPDATE Tasks SET IsDeleted=1 WHERE Id=@id", new { id = added[0] });
                Assert.False(await access.CanAccessTaskAsync(added[0], d.UserBId));
                Assert.DoesNotContain(added[0], await access.GetReadableTaskIdsAsync(d.ProductAId, d.UserBId, inputs));
            }
            foreach (var update in new[]
            {
                $"RoleId={deniedRole},Role='Other'",
                "RoleId=5,Role='developer',Status=0",
                "RoleId=5,Role='developer',Status=1,IS_DELETED=1"
            })
            {
                await connection.ExecuteAsync(
                    "UPDATE Product_Users SET " + update + " WHERE Product_ID=@p AND User_ID=@u",
                    new { p = d.ProductAId, u = d.UserBId });
                Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, d.ProductAId, d.UserBId));
                Assert.Empty(await access.GetReadableTaskIdsAsync(d.ProductAId, d.UserBId, inputs));
                Assert.False(await access.CanAccessTaskAsync(d.ExistingTaskId, d.UserBId));
            }
        }
        finally
        {
            if (added.Count > 0)
                await connection.ExecuteAsync("DELETE FROM Tasks WHERE Id IN @ids", new { ids = added });
            await connection.ExecuteAsync("""
                UPDATE Product_Users
                SET RoleId=5
                WHERE Product_ID=@p AND User_ID=@u;
                DELETE ProductRoles
                WHERE Id=@role
                """, new { p = d.ProductAId, u = d.UserBId, role = deniedRole });
        }
    }

    [Fact]
    public async Task Committed_concurrent_revoke_is_visible_to_next_single_and_batch_decision()
    {
        await using var d = await MobileTaskManagementFixture.CreateAsync(sql);
        var access = new WorkItemAccessService(sql.Configuration, null!);
        Assert.Contains(d.ExistingTaskId, await access.GetReadableTaskIdsAsync(d.ProductAId, d.UserBId, [d.ExistingTaskId]));
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoke = Task.Run(async () =>
        {
            await using var c = await sql.OpenConnectionAsync();
            await c.ExecuteAsync(
                "UPDATE Product_Users SET IS_DELETED=1 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.UserBId });
            committed.SetResult();
        });
        await committed.Task;
        await revoke;
        Assert.False(await access.CanAccessTaskAsync(d.ExistingTaskId, d.UserBId));
        Assert.Empty(await access.GetReadableTaskIdsAsync(d.ProductAId, d.UserBId, [d.ExistingTaskId]));
    }
}
