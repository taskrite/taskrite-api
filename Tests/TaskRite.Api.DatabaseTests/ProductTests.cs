using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Products;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class ProductTests(TestDatabase test)
{
    private const string Logo = "data:image/png;base64,iVBORw0KGgo=";

    private readonly ProductRepository _products = new(test.Configuration, NullLogger<ProductRepository>.Instance);
    private readonly ProductMemberRepository _members = new(test.Configuration);

    [Fact]
    public async Task Product_is_created_read_changed_and_deleted()
    {
        var account = await test.Data.ProductAsync();
        var owner = account.OwnerUserId;
        var created = (await _products.CreateProductAsync(
            new ProductCreateDto { name = TestData.Unique("made"), description = "text", status = 1, productImageUrl = Logo },
            owner,
            account.AccountId)).product;
        Assert.Equal(PrivateImageData.LogoUrl(created.id, Logo), created.productImageUrl);
        Assert.Equal(4, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ProductColumns WHERE ProductId=@id", new { created.id }));
        Assert.Equal("⏳", await test.Data.ScalarAsync<string>("SELECT Icon FROM dbo.ProductColumns WHERE ProductId=@id AND Status='inprogress'", new { created.id }));

        Assert.True(await _products.HasAccountAccessAsync(account.AccountId, owner));
        Assert.False(await _products.HasAccountAccessAsync(account.AccountId, owner + 1000));
        Assert.True(await _products.IsProductManagerAsync(created.id, owner));
        Assert.True(await _products.HasProductAccessAsync(created.id, owner));
        Assert.True(await _products.ProductExistsAsync(created.id));
        Assert.Equal(created.name, await _products.GetProductNameAsync(created.id));

        await _products.UpdateProductAsync(created.id, new ProductUpdateDto { name = created.name + "2", description = "other", manager_user_id = owner, status = 0 });
        var snapshot = await _products.GetProductAuditSnapshotAsync(created.id);
        Assert.Equal((created.name + "2", "other", owner, false, null), (snapshot!.Name, snapshot.Description, snapshot.ManagerUserId, snapshot.Status, snapshot.ProductImageUrl));

        Assert.Equal(1, (await Concurrency.TogetherAsync(4, _ => _products.DeleteProductAsync(created.id))).Count(deleted => deleted));
        Assert.False(await _products.ProductExistsAsync(created.id));
        Assert.Null(await _products.GetProductAuditSnapshotAsync(created.id));
    }

    [Fact]
    public async Task Directory_filters_pages_and_counts()
    {
        var product = await test.Data.ProductAsync();
        var owner = product.OwnerUserId;
        await test.Data.NewMemberAsync(product.Id);
        var name = TestData.Unique(@"Dir_100%\x");
        var second = (await _products.CreateProductAsync(new ProductCreateDto { name = name, status = 0, productImageUrl = Logo }, owner, product.AccountId)).product.id;
        await test.Data.ProductAsync();

        var (items, total) = await _products.GetProductsAsync(owner, 1, 10);
        Assert.Equal((2, 2), (items.Count, total));
        var listed = items.Single(item => item.id == product.Id);
        Assert.Equal((2, true, "Ada", product.AccountId), (listed.teamCount, listed.Status, listed.managerName, listed.accountId));
        // The address carries the revision that C# calculates from the stored image.
        Assert.Equal(PrivateImageData.LogoUrl(second, Logo), items.Single(item => item.id == second).productImageUrl);
        Assert.Equal(Logo, (await _products.GetProductsAsync(owner, 1, 10, legacyInlineLogos: true)).Items.Single(item => item.id == second).productImageUrl);

        var firstPage = await _products.GetProductsAsync(owner, 1, 1);
        var lastPage = await _products.GetProductsAsync(owner, 2, 1);
        Assert.Equal(new[] { product.Id, second }.Order(), firstPage.Items.Concat(lastPage.Items).Select(item => item.id).Order());
        Assert.Equal((2, 2), (firstPage.Total, lastPage.Total));
        Assert.Equal(second, Assert.Single((await _products.GetProductsAsync(owner, 1, 10, search: name.ToUpperInvariant())).Items).id);
        Assert.Equal(second, Assert.Single((await _products.GetProductsAsync(owner, 1, 10, search: @"%\x")).Items).id);
        Assert.Equal(product.Id, Assert.Single((await _products.GetProductsAsync(owner, 1, 10, status: "active", accountId: product.AccountId)).Items).id);
        Assert.Equal(second, Assert.Single((await _products.GetProductsAsync(owner, 1, 10, status: "inactive")).Items).id);
    }

    [Fact]
    public async Task Manager_must_be_a_member_and_changes_of_one_product_wait_for_each_other()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var outsider = await test.Data.UserAsync();
        await Assert.ThrowsAsync<ProductManagerNotEligibleException>(() => ManagedByAsync(product.Id, outsider));
        await test.WaitsForAsync(Concurrency.ProductRow(product.Id), () => ManagedByAsync(product.Id, member));
        Assert.True(await _products.IsProductManagerAsync(product.Id, member));
        Assert.False(await _members.SoftDeleteTeamMemberAsync(product.Id, member));
    }

    [Fact]
    public async Task Member_who_becomes_manager_is_not_removed_at_the_same_time()
    {
        var product = await test.Data.ProductAsync();
        for (var round = 0; round < 10; round++)
        {
            var member = await test.Data.NewMemberAsync(product.Id);
            await Concurrency.TogetherAsync(2, async index =>
            {
                if (index == 0)
                    return await _members.SoftDeleteTeamMemberAsync(product.Id, member);
                try
                {
                    await ManagedByAsync(product.Id, member);
                    return true;
                }
                catch (ProductManagerNotEligibleException)
                {
                    return false;
                }
            });
            // SQL Server reads the membership without keeping a lock on it, so there both can still succeed.
            if (test.IsPostgreSql && await _products.IsProductManagerAsync(product.Id, member))
                Assert.True(await _members.ActiveTeamMemberExistsAsync(product.Id, member));
        }
    }

    [Fact]
    public async Task Team_lists_members_and_removal_takes_their_grants()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id, roleId: 9);
        await test.Data.DepartmentAsync(product.Id, member);
        await test.Data.ExecuteAsync("INSERT INTO dbo.Product_User_Permissions (Product_ID, User_ID, Can_Delete_Tasks) VALUES (@Id, @member, 1)", new { product.Id, member });

        Assert.Equal((9, "QA Engineer"), await RoleAsync(product.Id, member));
        var team = await _members.GetTeamAsync(product.Id);
        Assert.Equal([(product.OwnerUserId, "CTO"), (member, "QA Engineer")], team.Select(item => (item.UserId, item.RoleName)).OrderBy(item => item.RoleName));
        Assert.Equal(["Ada Lovelace", "Ada Lovelace"], (await _members.GetProductUsersAsync(product.Id)).Select(user => user.Name));
        await test.Data.ExecuteAsync("UPDATE dbo.User_Profiles SET Surname=NULL WHERE User_ID=@member", new { member });
        Assert.EndsWith("@example.test", (await _members.GetProductUsersAsync(product.Id)).Single(user => user.UserId == member).Name);
        Assert.Equal("Ada Lovelace", await _members.GetUserDisplayNameAsync(product.OwnerUserId));

        var removed = await Concurrency.TogetherAsync(3, _ => _members.SoftDeleteTeamMemberAsync(product.Id, member));
        Assert.Contains(true, removed);
        Assert.False(await _members.ActiveTeamMemberExistsAsync(product.Id, member));
        Assert.Null(await _members.GetUserRoleAsync(product.Id, member));
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Department_Users WHERE User_ID=@member AND Is_Deleted=0", new { member }));
        Assert.Equal(0, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Product_User_Permissions WHERE User_ID=@member AND Can_Delete_Tasks=1", new { member }));
        Assert.False(await _members.SoftDeleteTeamMemberAsync(product.Id, product.OwnerUserId));
    }

    [Fact]
    public async Task Role_catalog_matches_the_code()
    {
        var roles = await new ProductRoleRepository(test.Configuration).GetRolesAsync();
        Assert.Equal(ProductRoles.All.Select(role => (role.Id, role.Name, role.CanManageMembers, role.CanAccessDeliveryControl, role.CanAccessBilling)).OrderBy(role => role.Id),
            roles.Select(role => (role.Id, role.Name, role.CanManageMembers, role.CanAccessDeliveryControl, role.CanAccessBilling)).OrderBy(role => role.Id));
    }

    [Fact]
    public async Task Cards_show_only_what_the_user_may_see()
    {
        var product = await test.Data.ProductAsync();
        var foreign = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        await test.Data.ExecuteAsync("INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@AccountId, @member, 'member')", new { product.AccountId, member });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Product_Invitations (Product_ID, Invited_Email, Invited_By_User_ID, RoleId, Status, Invite_Token, Token_Expiry)
            VALUES (@Id, 'a@example.test', @OwnerUserId, 5, 0, @token, @expiry)
            """,
            new { product.Id, product.OwnerUserId, token = TestData.Unique("t"), expiry = DateTime.UtcNow.AddDays(1) });
        await test.Data.InsertAsync("""
            INSERT INTO dbo.Product_Git_Integrations (ProductId, Provider, BaseUrl, ProjectName, ProjectId)
            VALUES (@Id, 'gitlab', 'https://git.example.test', 'Core', '7')
            """, new { product.Id });

        var card = Assert.Single(await CardsAsync(product.OwnerUserId, product.AccountId, product.Id, foreign.Id));
        Assert.Equal((product.Id, 1, 1), (card.ProductId, card.PendingInvitations, card.GitlabConnections));
        Assert.Equal("Core", Assert.Single(card.GitlabProjectNames));
        card = Assert.Single(await CardsAsync(member, product.AccountId, product.Id));
        Assert.Equal((0, 0), (card.PendingInvitations, card.GitlabConnections));
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.GitLab_User_Permissions (Product_ID, User_ID, GitLab_Config_ID, Permission_Key, Permission_State)
            VALUES (@Id, @member, NULL, 'gitlab.repository.view', 'allow')
            """, new { product.Id, member });
        Assert.Equal(1, Assert.Single(await CardsAsync(member, product.AccountId, product.Id)).GitlabConnections);

        var refused = await new ProductCardSummaryService(test.Configuration, new CurrentUser(member)).ReadAsync(new(foreign.AccountId, [foreign.Id]), default);
        Assert.False(refused.Succeeded);
    }

    /// <summary>Needs Billing/InstallationAccount.</summary>
    [Fact]
    public async Task Enterprise_products_share_the_installation_account()
    {
        var owner = await test.Data.UserAsync();
        var ids = await Concurrency.TogetherAsync(
            3,
            async _ => (await _products.CreateProductAsync(new ProductCreateDto { name = TestData.Unique("p"), status = 1 }, owner)).product.id);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(DISTINCT AccountId) FROM dbo.Products WHERE ID IN @ids", new { ids }));
    }

    /// <summary>Needs Billing/AccountQuotaTransaction.</summary>
    [Fact]
    public async Task Paid_plan_limits_the_number_of_products()
    {
        var saas = new ProductRepository(test.ConfigurationWith(("Deployment:Mode", "SaaS")), NullLogger<ProductRepository>.Instance);
        var product = await test.Data.ProductAsync();
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Subscriptions (AccountId, PlanId, Status)
            SELECT @AccountId, Id, 'active'
            FROM dbo.Plans
            WHERE Code='free'
            """, new { product.AccountId });

        // The free plan has three products and one exists.
        Assert.Equal(2, await Concurrency.CountSuccessesAsync<AccountQuotaExceededException>(5, _ =>
            saas.CreateProductAsync(new ProductCreateDto { name = TestData.Unique("p"), status = 1 }, product.OwnerUserId, product.AccountId)));
        Assert.Equal(3, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Products WHERE AccountId=@AccountId", new { product.AccountId }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => saas.CreateProductAsync(
            new ProductCreateDto { name = "x", status = 1 },
            product.OwnerUserId + 1000,
            product.AccountId));
    }

    private Task<ProductUpdateResponseDto> ManagedByAsync(int productId, int userId)
        => _products.UpdateProductAsync(productId, new ProductUpdateDto { name = TestData.Unique("managed"), description = "", manager_user_id = userId, status = 1 });

    private async Task<(int, string)> RoleAsync(int productId, int userId)
    {
        var role = (await _members.GetUserRoleAsync(productId, userId))!;
        return (role.RoleId, role.Role);
    }

    private async Task<IReadOnlyList<ProductCardSummary>> CardsAsync(int userId, int accountId, params int[] productIds)
        => (await new ProductCardSummaryService(test.Configuration, new CurrentUser(userId)).ReadAsync(new(accountId, productIds), default)).Value!.Items;

    private sealed record CurrentUser(int UserId) : ICurrentUserService
    {
        public bool IsAuthenticated => true;
    }
}
