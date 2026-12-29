using Dapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Audit;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Products;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>A deleted product keeps its data but is out of reach for everyone, and comes back complete when restored.</summary>
public sealed class ProductDeletionSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task A_product_with_chats_and_permissions_is_marked_and_can_be_restored()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var products = CreateProducts();
        Task<int> Rows(string table, string column)
            => sql.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM dbo.{table} WHERE {column}=@id", new { id = data.ProductAId });
        var members = await Rows("Product_Users", "Product_ID");

        Assert.True(await products.DeleteProductAsync(data.ProductAId));
        Assert.False(await products.DeleteProductAsync(data.ProductAId));

        Assert.Equal(1, await Rows("Products", "ID"));
        Assert.Equal(members, await Rows("Product_Users", "Product_ID"));
        Assert.Equal(1, await Rows("ChatGroups", "ProductId"));
        Assert.False(await products.HasProductAccessAsync(data.ProductAId, data.ManagerAUserId));

        await RestoreAsync(sql, data.ProductAId);
        Assert.True(await products.HasProductAccessAsync(data.ProductAId, data.ManagerAUserId));
        Assert.True(await products.HasProductAccessAsync(data.ProductAId, data.MemberAUserId));
    }

    [Fact]
    public async Task Owner_manager_and_members_cannot_find_or_open_a_deleted_product()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        var products = CreateProducts();
        var members = new ProductMemberRepository(fixture.Configuration);
        var access = new WorkItemAccessService(fixture.Configuration, new ProductAccessService(fixture.Configuration));
        var presence = new ChatPresenceStore(fixture.Configuration);
        Assert.True(await products.IsProductManagerAsync(data.ProductAId, data.ManagerAUserId));
        Assert.Contains(data.GroupAId, await presence.GetActiveConversationIdsAsync(data.ManagerAUserId));

        await products.DeleteProductAsync(data.ProductAId);

        Assert.False(await products.IsProductManagerAsync(data.ProductAId, data.ManagerAUserId));
        Assert.False(await products.ProductExistsAsync(data.ProductAId));
        Assert.Null(await products.GetProductAuditSnapshotAsync(data.ProductAId));
        Assert.Empty(await members.GetTeamAsync(data.ProductAId));
        Assert.Null(await members.GetUserRoleAsync(data.ProductAId, data.MemberAUserId));
        Assert.False(await access.CanAccessChatGroupAsync(data.GroupAId, data.MemberAUserId));
        Assert.DoesNotContain(data.GroupAId, await presence.GetActiveConversationIdsAsync(data.ManagerAUserId));
        Assert.False(await new AuditLogRepository(fixture.Configuration).CanViewProductAuditAsync(data.ProductAId, data.ManagerAUserId));
        foreach (var userId in new[] { data.ManagerAUserId, data.MemberAUserId })
        {
            Assert.False(await products.HasProductAccessAsync(data.ProductAId, userId));
            Assert.DoesNotContain((await products.GetProductsAsync(userId, 1, 100)).Items, product => product.id == data.ProductAId);
        }
    }

    [Fact]
    public async Task A_deleted_product_does_not_count_against_the_plan_and_accepts_no_call()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var account = await sql.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@id", new { id = data.ProductAId });
        var billing = new BillingRepository(fixture.Configuration);
        var calls = new CallAccess(
            fixture.Configuration,
            new WorkItemAccessService(fixture.Configuration, new ProductAccessService(fixture.Configuration)));
        await calls.ValidateWorkspaceAsync(data.ProductAId, account, data.ManagerAUserId, default);
        Assert.Equal(1, await billing.CountUsageAsync(account, "MaxProducts"));
        var installed = await billing.CountEnterpriseUsageAsync("MaxProducts");

        await CreateProducts().DeleteProductAsync(data.ProductAId);

        Assert.Equal(0, await billing.CountUsageAsync(account, "MaxProducts"));
        Assert.Equal(installed - 1, await billing.CountEnterpriseUsageAsync("MaxProducts"));
        Assert.Null(await billing.GetAccountIdForProductAsync(data.ProductAId));
        await Assert.ThrowsAsync<HubException>(() => calls.ValidateWorkspaceAsync(data.ProductAId, account, data.ManagerAUserId, default));
    }

    [Fact]
    public async Task Files_of_a_deleted_product_use_storage_for_another_thirty_days()
    {
        const int fileBytes = 700_000;
        await using var quota = await QuotaFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var productId = quota.Data.ProductAId;
        var account = await sql.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@productId", new { productId });
        var billing = new BillingRepository(fixture.Configuration);
        Task SetDeletedAsync(int daysAgo) => sql.ExecuteAsync("""
            UPDATE dbo.Products
            SET Deleted_At=DATEADD(DAY,-@daysAgo,SYSUTCDATETIME())
            WHERE ID=@productId
            """, new { daysAgo, productId });
        async Task UploadAsync()
        {
            await using var transaction = sql.BeginTransaction();
            await AccountQuotaTransaction.EnsureStorageAsync(sql, transaction, account, fileBytes, default);
        }

        try
        {
            await sql.ExecuteAsync("""
                INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue) VALUES(@plan,'StorageMb',1,1);
                INSERT dbo.CDN_Files(Product_ID,Uploaded_By,Module,Original_Name,Stored_Name,File_Path,Mime_Type,File_Size)
                VALUES(@productId,@user,'general','synthetic.txt','fixture.txt','general/fixture.txt','text/plain',@fileBytes);
                """, new { plan = quota.Plan, productId, user = quota.Data.ManagerAUserId, fileBytes });

            await CreateProducts().DeleteProductAsync(productId);
            Assert.Equal(1, await billing.CountUsageAsync(account, "StorageMb"));
            await Assert.ThrowsAsync<AccountQuotaExceededException>(UploadAsync);

            await SetDeletedAsync(daysAgo: 29);
            Assert.Equal(1, await billing.CountUsageAsync(account, "StorageMb"));
            await Assert.ThrowsAsync<AccountQuotaExceededException>(UploadAsync);

            await SetDeletedAsync(daysAgo: 31);
            Assert.Equal(0, await billing.CountUsageAsync(account, "StorageMb"));
            await UploadAsync();
        }
        finally
        {
            await sql.ExecuteAsync("DELETE dbo.CDN_Files WHERE Product_ID=@productId", new { productId });
        }
    }

    [Fact]
    public async Task An_invitation_to_a_deleted_product_is_not_listed_opened_or_accepted()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var invitations = new ProductInvitationRepository(fixture.Configuration);
        var email = await sql.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = data.OutsiderBUserId });
        var dto = new InvitationCreateDto
        {
            product_id = data.ProductAId,
            invited_email = email!,
            invited_user_name = "Synthetic",
            role_name = "Software Developer"
        };
        var token = Guid.NewGuid().ToString("N");
        try
        {
            var invitation = await invitations.CreateInvitationAsync(
                dto,
                data.OutsiderBUserId,
                data.ManagerAUserId,
                "Software Developer",
                token,
                DateTime.UtcNow.AddDays(1));
            Assert.Single(await invitations.GetMyInvitationsAsync(data.OutsiderBUserId));

            await CreateProducts().DeleteProductAsync(data.ProductAId);

            Assert.Empty(await invitations.GetMyInvitationsAsync(data.OutsiderBUserId));
            Assert.Null(await invitations.GetInvitationByTokenAsync(token));
            Assert.Null(await invitations.GetInvitationProcessInfoAsync(invitation.InvitationId));
            Assert.Null(await invitations.GetInvitationCancelInfoAsync(invitation.InvitationId));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => invitations.AcceptInvitationAsync(
                invitation.InvitationId,
                data.ProductAId,
                data.OutsiderBUserId));

            await RestoreAsync(sql, data.ProductAId);
            Assert.Single(await invitations.GetMyInvitationsAsync(data.OutsiderBUserId));
        }
        finally
        {
            await sql.ExecuteAsync("DELETE dbo.Product_Invitations WHERE Product_ID=@id", new { id = data.ProductAId });
        }
    }

    private ProductRepository CreateProducts() => new(fixture.Configuration, NullLogger<ProductRepository>.Instance);

    private static Task RestoreAsync(SqlConnection sql, int productId)
        => sql.ExecuteAsync("UPDATE dbo.Products SET Deleted_At=NULL WHERE ID=@productId", new { productId });
}
