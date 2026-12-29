using Dapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Calls;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class VoiceCallAccessIntegrationTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task DirectAndGroupConversationsRequireActiveSameTenantMembership()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var db = await fixture.OpenConnectionAsync();
        var account = await db.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@id", new { id = tenant.ProductAId });
        await db.ExecuteAsync(@"UPDATE dbo.ChatGroups SET IsGroup=0 WHERE Id=@groupId;
            IF NOT EXISTS (SELECT 1 FROM dbo.AccountUsers WHERE AccountId=@account AND UserId=@member)
                INSERT dbo.AccountUsers(AccountId,UserId,Role) VALUES(@account,@member,'member')",
            new { groupId = tenant.GroupAId, account, member = tenant.MemberAUserId });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var products = new ProductAccessService(fixture.Configuration);
        var access = new CallAccess(fixture.Configuration, new WorkItemAccessService(fixture.Configuration, products));
        var allowed = await access.ReadAsync(tenant.GroupAId, tenant.ProductAId, account, tenant.ManagerAUserId, default);
        Assert.Equal(2, allowed.Members.Length);
        Assert.False(allowed.IsGroup);
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account + 100000,
            tenant.ManagerAUserId,
            default));
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupBId,
            tenant.ProductAId,
            account,
            tenant.ManagerAUserId,
            default));
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account,
            tenant.ViewerAUserId,
            default));
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account,
            tenant.OutsiderBUserId,
            default));
        await db.ExecuteAsync(
            "UPDATE dbo.AccountUsers SET IsDeleted=1 WHERE AccountId=@account AND UserId=@member",
            new { account, member = tenant.MemberAUserId });
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account,
            tenant.ManagerAUserId,
            default));
        await db.ExecuteAsync("""
            UPDATE dbo.AccountUsers
            SET IsDeleted=0
            WHERE AccountId=@account AND UserId=@member;
            UPDATE dbo.Product_Users
            SET IS_DELETED=1
            WHERE Product_ID=@product AND User_ID=@member
            """, new { account, member = tenant.MemberAUserId, product = tenant.ProductAId });
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account,
            tenant.ManagerAUserId,
            default));
        await db.ExecuteAsync("""
            UPDATE dbo.Product_Users
            SET IS_DELETED=0
            WHERE Product_ID=@product AND User_ID=@member;
            UPDATE dbo.ChatGroups
            SET IsGroup=1
            WHERE Id=@groupId
            """, new { member = tenant.MemberAUserId, product = tenant.ProductAId, groupId = tenant.GroupAId });
        var group = await access.ReadAsync(tenant.GroupAId, tenant.ProductAId, account, tenant.ManagerAUserId, default);
        Assert.True(group.IsGroup);
        Assert.Equal(2, group.Members.Length);
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account,
            tenant.ViewerAUserId,
            default));
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account,
            tenant.OutsiderBUserId,
            default));
        await db.ExecuteAsync(
            "UPDATE dbo.AccountUsers SET IsDeleted=1 WHERE AccountId=@account AND UserId=@member",
            new { account, member = tenant.MemberAUserId });
        // An unavailable group member must not prevent other authorized members from talking.
        Assert.True((await access.ReadAsync(tenant.GroupAId, tenant.ProductAId, account, tenant.ManagerAUserId, default)).IsGroup);
        await Assert.ThrowsAsync<HubException>(() => access.ReadAsync(
            tenant.GroupAId,
            tenant.ProductAId,
            account,
            tenant.MemberAUserId,
            default));
    }
}
