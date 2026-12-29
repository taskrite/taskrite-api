using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class RoleUpdateDeadlockTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    // The read query of an earlier release, kept to show the lock order that caused deadlocks.
    const string LegacyRead = @"SELECT pr.Name Role,pr.CanManageMembers,pr.CanAccessBilling,
              CAST(ISNULL(perms.Can_Delete_Tasks,0) AS bit) CanDeleteTasks,
              CAST(ISNULL(perms.Can_Manage_Sprints,0) AS bit) CanManageSprints,
              CAST(CASE WHEN p.Owner_User_ID=@actorUserId OR p.Manager_User_ID=@actorUserId OR ISNULL(perms.Can_Edit_Other_Tasks,0)=1 THEN 1 ELSE 0 END AS bit) CanEditOtherTasks,
              CAST(CASE WHEN pr.CanAccessDeliveryControl=1 OR ISNULL(perms.Can_Access_Delivery_Control,0)=1 THEN 1 ELSE 0 END AS bit) CanAccessDeliveryControl,
              CAST(CASE WHEN p.Owner_User_ID=@actorUserId OR p.Manager_User_ID=@actorUserId OR ISNULL(perms.Can_Assign_Support_Tickets,
                  0)=1 THEN 1 ELSE 0 END AS bit) CanAssignSupportTickets
            FROM dbo.Product_Users pu JOIN dbo.Products p ON p.ID=pu.Product_ID
            JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId AND pr.IsActive=1
            LEFT JOIN dbo.Product_User_Permissions perms ON perms.Product_ID=pu.Product_ID AND perms.User_ID=pu.User_ID
            WHERE pu.Product_ID=@productId AND pu.User_ID=@actorUserId AND ISNULL(pu.IS_DELETED,0)=0 AND ISNULL(pu.Status,1)=1";

    [Fact]
    public async Task Legacy_shared_read_then_update_lock_cycle_reproduces_1205()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var a = await sql.OpenConnectionAsync();
        await using var b = await sql.OpenConnectionAsync();
        await using var ta = a.BeginTransaction(IsolationLevel.Serializable);
        await using var tb = b.BeginTransaction(IsolationLevel.Serializable);
        try
        {
            var args = new { productId = d.ProductAId, actorUserId = d.ManagerAUserId };
            await a.QueryAsync(LegacyRead, args, ta);
            await b.QueryAsync(LegacyRead, args, tb);
            await a.ExecuteScalarAsync<int>("""
                SELECT RoleId
                FROM dbo.Product_Users WITH(UPDLOCK,HOLDLOCK)
                WHERE Product_ID=@p AND User_ID=@u
                """, new { p = d.ProductAId, u = d.MemberAUserId }, ta);
            var writing = a.ExecuteAsync(
                "UPDATE dbo.Product_Users SET RoleId=2 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.MemberAUserId },
                ta);
            var converting = b.ExecuteScalarAsync<int>("""
                SELECT RoleId
                FROM dbo.Product_Users WITH(UPDLOCK,HOLDLOCK)
                WHERE Product_ID=@p AND User_ID=@u
                """, new { p = d.ProductAId, u = d.MemberAUserId }, tb);
            try
            {
                await Task.WhenAll(writing, converting).WaitAsync(TimeSpan.FromSeconds(20));
                Assert.Fail("The earlier query no longer causes a deadlock.");
            }
            catch (SqlException e) when (e.Number == 1205)
            {
                // The deadlock this test is about.
            }
        }
        finally
        {
            try
            {
                await ta.RollbackAsync();
            }
            catch (InvalidOperationException) { }
            try
            {
                await tb.RollbackAsync();
            }
            catch (InvalidOperationException) { }
        }
    }
}
