using Dapper;
using Microsoft.Extensions.Caching.Memory;
using TaskRite.Api.Application.ProductUserManagement.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.ProductUserManagement;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class TenantIsolationSqlIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _fixture;

    public TenantIsolationSqlIntegrationTests(SqlServerIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ChatGroupAccess_RequiresProductAccessAndGroupMembership()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var service = CreateWorkItemAccessService();

        Assert.Equal(tenant.ProductAId, await service.GetChatGroupProductIdAsync(tenant.GroupAId));
        Assert.True(await service.CanAccessChatGroupAsync(tenant.GroupAId, tenant.ManagerAUserId));
        Assert.True(await service.CanAccessChatGroupAsync(tenant.GroupAId, tenant.MemberAUserId));
        Assert.False(await service.CanAccessChatGroupAsync(tenant.GroupAId, tenant.ViewerAUserId));
        Assert.False(await service.CanAccessChatGroupAsync(tenant.GroupAId, tenant.OutsiderBUserId));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ChatMessageAccess_IsDerivedFromMessageGroupAndTenantMembership()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var service = CreateWorkItemAccessService();

        Assert.True(await service.CanAccessChatMessageAsync(tenant.MessageAId, tenant.ManagerAUserId));
        Assert.True(await service.CanAccessChatMessageAsync(tenant.MessageAId, tenant.MemberAUserId));
        Assert.False(await service.CanAccessChatMessageAsync(tenant.MessageAId, tenant.ViewerAUserId));
        Assert.False(await service.CanAccessChatMessageAsync(tenant.MessageAId, tenant.OutsiderBUserId));
        Assert.False(await service.CanAccessChatMessageAsync(tenant.MessageBId, tenant.MemberAUserId));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ProductUserPermissionUpsert_RejectsForeignProductUserRelation()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var repository = new ProductUserManagementRepository(_fixture.Configuration);

        var updated = await repository.UpsertProductUserPermissionsAsync(new UpdateProductUserPermissionsRequest
        {
            ProductId = tenant.ProductBId,
            UserId = tenant.MemberAUserId,
            CanDeleteTasks = true,
            CanManageSprints = true,
            CanEditOtherTasks = true,
            CanAccessDeliveryControl = true,
            CanAssignSupportTickets = true
        }, tenant.ManagerAUserId);

        Assert.False(updated);

        await using var connection = await _fixture.OpenConnectionAsync();
        var count = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.Product_User_Permissions
            WHERE Product_ID = @ProductId AND User_ID = @UserId",
            new { ProductId = tenant.ProductBId, UserId = tenant.MemberAUserId });
        Assert.Equal(0, count);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ProductUserPermissions_AreScopedToActualProductMembership()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var repository = new ProductUserManagementRepository(_fixture.Configuration);

        Assert.True(await repository.CanManageProductUsersAsync(tenant.ProductAId, tenant.ManagerAUserId));
        Assert.False(await repository.CanManageProductUsersAsync(tenant.ProductBId, tenant.ManagerAUserId));
        Assert.Null(await repository.GetProductUserPermissionsAsync(tenant.ProductBId, tenant.MemberAUserId));

        await using (var admission = await _fixture.OpenConnectionAsync())
            await admission.ExecuteAsync("""
                INSERT dbo.Product_User_Permissions(Product_ID,User_ID,Can_Delete_Tasks,Can_Manage_Sprints,Can_Edit_Other_Tasks,
                    Can_Access_Delivery_Control,Can_Assign_Support_Tickets)
                VALUES(@ProductId,@UserId,1,0,1,0,1)
                """, new { ProductId = tenant.ProductAId, UserId = tenant.ManagerAUserId });
        var updated = await repository.UpsertProductUserPermissionsAsync(new UpdateProductUserPermissionsRequest
        {
            ProductId = tenant.ProductAId,
            UserId = tenant.MemberAUserId,
            CanDeleteTasks = true,
            CanManageSprints = false,
            CanEditOtherTasks = true,
            CanAccessDeliveryControl = false,
            CanAssignSupportTickets = true
        }, tenant.ManagerAUserId);

        Assert.True(updated);

        var permissions = await repository.GetProductUserPermissionsAsync(tenant.ProductAId, tenant.MemberAUserId);
        Assert.NotNull(permissions);
        Assert.True(permissions.CanDeleteTasks);
        Assert.False(permissions.CanManageSprints);
        Assert.True(permissions.CanEditOtherTasks);
        Assert.False(permissions.CanAccessDeliveryControl);
        Assert.True(permissions.CanAssignSupportTickets);
    }

    private WorkItemAccessService CreateWorkItemAccessService()
    {
        var productAccess = new ProductAccessService(_fixture.Configuration);
        return new WorkItemAccessService(_fixture.Configuration, productAccess);
    }
}
