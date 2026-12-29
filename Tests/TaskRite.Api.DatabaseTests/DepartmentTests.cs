using Dapper;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Infrastructure.Departments;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class DepartmentTests(TestDatabase test)
{
    private readonly DepartmentRepository _departments = new(test.Configuration);
    private readonly DepartmentMemberRepository _members = new(test.Configuration);
    private readonly DepartmentCategoryRepository _categories = new(test.Configuration);

    private Task<int> CategoryAsync(TestProduct product, string name)
        => _categories.CreateCategoryAsync(product.Id, product.OwnerUserId, new() { Name = name, Description = "d" });

    [Fact]
    public async Task Department_is_created_changed_listed_and_deleted()
    {
        var product = await test.Data.ProductAsync();
        var owner = product.OwnerUserId;
        Assert.True(await _departments.ProductExistsAsync(product.Id));
        Assert.True(await _departments.IsProductManagerAsync(product.Id, owner));
        Assert.False(await _departments.IsProductManagerAsync(product.Id, await test.Data.NewMemberAsync(product.Id)));

        var first = await _departments.CreateAsync(product.Id, owner, new() { Name = "İnsan 100%", Description = "People", Email = " hr@example.test " });
        var second = await _departments.CreateAsync(product.Id, owner, new() { Name = "Beta", SortOrder = 5 });
        var undated = await test.Data.DepartmentAsync(product.Id, "Undated");
        var detail = (await _departments.GetDetailAsync(product.Id, first))!;
        Assert.Equal(
            ("İnsan 100%", "People", "hr@example.test", "GENERAL", "general"),
            (detail.name, detail.description, detail.email, detail.categoryCode, detail.dashboardTemplateKey));
        Assert.True(await _departments.IsDepartmentManagerAsync(first, owner));

        var member = await test.Data.NewMemberAsync(product.Id);
        await _members.AddDepartmentMemberAsync(product.Id, first, member, "Member", false);
        await _members.AddDepartmentMemberAsync(product.Id, first, owner, "Manager", false);
        // The place of somebody who left the product does not count.
        var left = await test.Data.NewMemberAsync(product.Id);
        await _members.AddDepartmentMemberAsync(product.Id, first, left, "Member", false);
        await test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED = 1 WHERE User_ID = @left", new { left });

        var all = await _departments.ListAsync(product.Id, 1, 10, usePagination: false);
        Assert.Equal([second, first, undated], all.Items.Select(department => department.id).OrderByDescending(id => id == second).ThenByDescending(id => id == first));
        Assert.Equal(undated, all.Items.Last().id);
        Assert.Equal(3, all.Total);
        var listed = all.Items.Single(department => department.id == first);
        Assert.Equal((2, 2), (listed.userCount, listed.memberCount));
        Assert.Equal([owner, member], listed.memberPreview.Select(shown => shown.userId));

        var pages = new List<int>();
        for (var page = 1; page <= 3; page++)
            pages.AddRange((await _departments.ListAsync(product.Id, page, 1, usePagination: true)).Items.Select(department => department.id));
        Assert.Equal(all.Items.Select(department => department.id), pages);
        async Task<List<int>> Find(string? search, string? status = null)
            => (await _departments.ListAsync(product.Id, 1, 10, true, search, status)).Items.Select(department => department.id).ToList();
        Assert.Equal([first], await Find("PEOPLE"));
        Assert.Equal([second], await Find("bEtA"));
        Assert.Equal([first], await Find(null, "ACTIVE"));
        Assert.Equal([second, undated], await Find(null, "Inactive"));

        await _departments.UpdateAsync(second, new() { Name = "Gamma", CategoryId = 2 });
        Assert.Equal(
            ("Gamma", "IT", (string?)null),
            await _departments.GetDetailAsync(product.Id, second) is { } changed ? (changed.name, changed.categoryCode, changed.email) : default);
        var snapshot = (await _departments.GetAuditSnapshotAsync(product.Id, first))!;
        Assert.Equal((owner, "Ada Lovelace", 2, false), (snapshot.CreatedBy, snapshot.ManagerDisplayName, snapshot.MemberCount, snapshot.IsDeleted));

        await _departments.DeleteAsync(first);
        Assert.False(await _departments.DepartmentExistsAsync(product.Id, first));
        Assert.True((await _departments.GetAuditSnapshotAsync(product.Id, first))!.IsDeleted);
        await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => _departments.UpdateAsync(first, new() { Name = "x" }));
    }

    [Fact]
    public async Task Categories_belong_to_one_product_and_have_unique_codes()
    {
        var product = await test.Data.ProductAsync();
        var other = await test.Data.ProductAsync();
        var category = await CategoryAsync(product, "Field Service");
        Assert.True(await _categories.DepartmentCategoryExistsAsync(product.Id, category));
        Assert.False(await _categories.DepartmentCategoryExistsAsync(other.Id, category));
        var listed = await _categories.GetCategoriesAsync(product.Id);
        Assert.Equal("GENERAL", listed.First().code);
        Assert.Equal((category, "FIELD_SERVICE", "Field Service", false), listed.Last() is var last ? (last.id, last.code, last.name, last.isSystem) : default);

        await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => CategoryAsync(product, "field service"));
        await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => CategoryAsync(product, "general"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _categories.CreateCategoryAsync(product.Id, other.OwnerUserId, new() { Name = "x" }));
        await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => _departments.CreateAsync(other.Id, other.OwnerUserId, new() { Name = "x", CategoryId = category }));
        var department = await _departments.CreateAsync(other.Id, other.OwnerUserId, new() { Name = "x" });
        await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => _departments.UpdateAsync(department, new() { Name = "x", CategoryId = category }));

        for (var round = 0; round < 20; round++)
            Assert.Equal(1, await Concurrency.CountSuccessesAsync<DepartmentCategoryUnavailableException>(5, _ => CategoryAsync(product, "Raced " + round)));
    }

    [Fact]
    public async Task New_department_waits_for_a_category_that_is_being_withdrawn()
    {
        var product = await test.Data.ProductAsync();
        var category = await CategoryAsync(product, "Temporary");
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Department_Categories SET Is_Active = 0 WHERE ID = @category", new { category }, transaction);
        var pending = _departments.CreateAsync(product.Id, product.OwnerUserId, new() { Name = "Late", CategoryId = category });
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => pending);
        Assert.Equal(0, (await _departments.ListAsync(product.Id, 1, 10, false)).Total);
    }

    [Fact]
    public async Task Membership_is_added_removed_and_restored_with_one_primary_department()
    {
        var product = await test.Data.ProductAsync();
        var user = await test.Data.NewMemberAsync(product.Id);
        var first = await test.Data.DepartmentAsync(product.Id);
        var second = await test.Data.DepartmentAsync(product.Id);
        Assert.True(await _members.UserExistsAsync(user));
        Assert.True(await _members.ProductUserExistsAsync(product.Id, user));
        Assert.False(await _members.DepartmentMemberRecordExistsAsync(first, user));
        Task<int> Primary() => test.Data.ScalarAsync<int>("""
            SELECT MAX(CASE WHEN Is_Primary = 1 THEN Department_ID ELSE 0 END)
            FROM dbo.Department_Users
            WHERE User_ID = @user AND Is_Deleted = 0
            """, new { user });

        await _members.AddDepartmentMemberAsync(product.Id, first, user, "Member", true);
        await _members.AddDepartmentMemberAsync(product.Id, second, user, "Member", true);
        Assert.Equal(second, await Primary());
        await _members.SetPrimaryDepartmentAsync(product.Id, first, user);
        Assert.Equal(first, await Primary());
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Department_Users WHERE User_ID = @user AND Is_Primary = 1", new { user }));

        await _members.SetDepartmentMemberRoleAsync(first, user, "Manager");
        var shown = Assert.Single(await _members.GetUsersAsync(first));
        Assert.Equal((user, "Ada Lovelace", "Manager", true), (shown.userId, shown.userName, shown.role, shown.isPrimary));
        Assert.Equal(("Ada Lovelace", "Manager"), await _members.GetDepartmentMemberSnapshotAsync(first, user) is { } place ? (place.DisplayName, place.Role) : default);
        Assert.Equal(("Ada Lovelace", "Member", 0), await _members.GetUserSnapshotAsync(user) is { } person ? (person.DisplayName, person.Role, person.DepartmentId) : default);

        await _members.RemoveDepartmentMemberAsync(first, user);
        Assert.True(await _members.DeletedDepartmentMemberExistsAsync(first, user));
        Assert.False(await _members.ActiveDepartmentMemberExistsAsync(first, user));
        await _members.ReactivateDepartmentMemberAsync(product.Id, first, user, true);
        Assert.True(await _members.ActiveDepartmentMemberExistsAsync(first, user));
        Assert.Equal(first, await Primary());
    }

    [Fact]
    public async Task Primary_department_stays_when_the_change_fails()
    {
        var product = await test.Data.ProductAsync();
        var user = await test.Data.NewMemberAsync(product.Id);
        var first = await test.Data.DepartmentAsync(product.Id);
        var second = await test.Data.DepartmentAsync(product.Id);
        await _members.AddDepartmentMemberAsync(product.Id, first, user, "Member", true);
        Task<int> Primary() => test.Data.ScalarAsync<int>("""
            SELECT SUM(CASE WHEN Is_Primary = 1 THEN Department_ID ELSE 0 END)
            FROM dbo.Department_Users
            WHERE User_ID = @user AND Is_Deleted = 0
            """, new { user });

        // The user left the second department meanwhile.
        await _members.SetPrimaryDepartmentAsync(product.Id, second, user);
        Assert.Equal(first, await Primary());

        await _members.AddDepartmentMemberAsync(product.Id, second, user, "Member", false);
        for (var round = 0; round < 10; round++)
        {
            await Concurrency.TogetherAsync(4, async index =>
            {
                await _members.SetPrimaryDepartmentAsync(product.Id, index % 2 == 0 ? first : second, user);
                return true;
            });
            Assert.Contains(await Primary(), new[] { first, second });
        }
    }

    [Fact]
    public async Task Department_limit_of_the_plan_holds_for_parallel_requests()
    {
        var product = await test.Data.ProductAsync();
        await test.Data.SubscribeAsync(product.AccountId, ("MaxDepartments", 10));
        for (var i = 0; i < 8; i++)
            await test.Data.DepartmentAsync(product.Id);
        var saas = new DepartmentRepository(test.ConfigurationWith(("Deployment:Mode", "SaaS")));
        var created = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => Task.Run(async () =>
        {
            try
            {
                return await saas.CreateAsync(product.Id, product.OwnerUserId, new() { Name = "D" + i });
            }
            catch (AccountQuotaExceededException)
            {
                return 0;
            }
        })));
        Assert.Equal(2, created.Count(id => id > 0));
        Assert.Equal(10, (await saas.ListAsync(product.Id, 1, 50, false)).Total);
    }
}
