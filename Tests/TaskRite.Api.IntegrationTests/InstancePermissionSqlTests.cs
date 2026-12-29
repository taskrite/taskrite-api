using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.ProductUserManagement.Models;
using TaskRite.Api.Infrastructure.ProductUserManagement;
using TaskRite.Api.Infrastructure.UserManagement;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Existing module initializer and owned SQL fixture remain mandatory. No migrations are executed here.
public sealed class InstancePermissionSqlTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Theory]
    [InlineData(2, "Product Owner")]
    [InlineData(3, "Project Manager")]
    [Trait("Category", "SqlServerIntegration")]
    public async Task Live_role_revocation_self_promotion_foreign_product_and_unowned_permissions_are_denied(int roleId, string role)
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new ProductUserManagementRepository(sql.Configuration);
        await c.ExecuteAsync(
            "UPDATE dbo.Product_Users SET RoleId=@roleId WHERE Product_ID=@p AND User_ID=@u",
            new { roleId, p = d.ProductAId, u = d.ManagerAUserId });
        Assert.False(await repo.UpdateProductUserRoleAsync(d.ProductAId, d.ManagerAUserId, "CTO", d.ManagerAUserId, role));
        Assert.False(await repo.UpdateProductUserRoleAsync(d.ProductAId, d.MemberAUserId, "CTO", d.ManagerAUserId, "Software Developer"));
        Assert.False(await repo.UpdateProductUserRoleAsync(d.ProductBId, d.OutsiderBUserId, "Software Developer", d.ManagerAUserId, "CTO"));
        // A member with a managing role, who neither owns nor manages the product, grants only what they hold themselves.
        await c.ExecuteAsync(
            "UPDATE dbo.Product_Users SET RoleId=@roleId WHERE Product_ID=@p AND User_ID=@u",
            new { roleId, p = d.ProductAId, u = d.ViewerAUserId });
        Assert.False(await repo.UpsertProductUserPermissionsAsync(
            new UpdateProductUserPermissionsRequest { ProductId = d.ProductAId, UserId = d.MemberAUserId, CanDeleteTasks = true },
            d.ViewerAUserId));
        Assert.False(await repo.UpsertProductUserPermissionsAsync(
            new UpdateProductUserPermissionsRequest { ProductId = d.ProductAId, UserId = d.MemberAUserId, CanManageSprints = true },
            d.ViewerAUserId));
        Assert.True(await repo.UpdateProductUserRoleAsync(
            d.ProductAId,
            d.MemberAUserId,
            "Software Developer",
            d.ManagerAUserId,
            "Software Developer"));
        await c.ExecuteAsync(
            "UPDATE dbo.Product_Users SET RoleId=5 WHERE Product_ID=@p AND User_ID=@u",
            new { p = d.ProductAId, u = d.ManagerAUserId });
        Assert.False(await repo.UpdateProductUserRoleAsync(
            d.ProductAId,
            d.MemberAUserId,
            "Software Developer",
            d.ManagerAUserId,
            "Software Developer"));
    }

    [Theory]
    [InlineData("Owner_User_ID")]
    [InlineData("Manager_User_ID")]
    [Trait("Category", "SqlServerIntegration")]
    public async Task Owner_and_manager_grant_task_deletion_and_sprints_without_a_permission_row_of_their_own(string position)
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new ProductUserManagementRepository(sql.Configuration);
        await c.ExecuteAsync($"""
            UPDATE dbo.Products
            SET Owner_User_ID=@other,Manager_User_ID=@other
            WHERE ID=@p;
            UPDATE dbo.Products
            SET {position}=@actor
            WHERE ID=@p
            """,
            new { p = d.ProductAId, actor = d.ManagerAUserId, other = d.ViewerAUserId });
        Assert.True(await repo.UpsertProductUserPermissionsAsync(
            new UpdateProductUserPermissionsRequest
            {
                ProductId = d.ProductAId,
                UserId = d.MemberAUserId,
                CanDeleteTasks = true,
                CanManageSprints = true
            },
            d.ManagerAUserId));
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.Product_User_Permissions
            WHERE Product_ID=@p AND User_ID=@u AND Can_Delete_Tasks=1 AND Can_Manage_Sprints=1
            """, new { p = d.ProductAId, u = d.MemberAUserId }));
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.Product_User_Permissions WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.ManagerAUserId }));
    }

    internal static UserManagementRepository Users(SqlServerIntegrationFixture sql, string mode = "Enterprise")
        => new(new ConfigurationBuilder()
            .AddConfiguration(sql.Configuration)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Deployment:Mode"] = mode })
            .Build());

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task Explicit_instance_grant_is_required_and_revoked_writes_are_atomic()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = Users(sql);
        Assert.False(await repo.CanManageInstanceUsersAsync(d.ManagerAUserId));
        Assert.Empty(await repo.GetUsersAsync(d.ManagerAUserId));
        try
        {
            await c.ExecuteAsync("""
                INSERT dbo.Enterprise_UserManagement_Grants(UserId,IsEnabled,GrantedByOperator,ChangeReason)
                VALUES(@u,1,'owned-test','synthetic allowlist')
                """, new { u = d.ManagerAUserId });
            Assert.True(await repo.CanManageInstanceUsersAsync(d.ManagerAUserId));
            Assert.NotEmpty(await repo.GetUsersAsync(d.ManagerAUserId));
            Assert.True(await repo.UpdateUserAsync(
                d.MemberAUserId,
                new() { Mail = d.MemberAUsername + "@example.invalid", Name = "Synthetic", Surname = "Permission" },
                d.ManagerAUserId));
            Assert.False(await Users(sql, "SaaS").CanManageInstanceUsersAsync(d.ManagerAUserId));
            await c.ExecuteAsync(
                "UPDATE dbo.Enterprise_UserManagement_Grants SET IsEnabled=0 WHERE UserId=@u",
                new { u = d.ManagerAUserId });
            Assert.False(await repo.CanManageInstanceUsersAsync(d.ManagerAUserId));
            Assert.Empty(await repo.GetUsersAsync(d.ManagerAUserId));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.UpdatePasswordAsync(
                d.MemberAUserId,
                "MUST_NOT_PERSIST",
                d.ManagerAUserId));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.UpdateUserAsync(
                d.MemberAUserId,
                new() { Mail = "denied@example.invalid", Name = "Denied", Surname = "Denied" },
                d.ManagerAUserId));
            Assert.NotEqual(
                "MUST_NOT_PERSIST",
                await c.ExecuteScalarAsync<string>("SELECT Password FROM dbo.Users WHERE ID=@u", new { u = d.MemberAUserId }));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Enterprise_UserManagement_Grants WHERE UserId=@u", new { u = d.ManagerAUserId });
        }
    }
}
