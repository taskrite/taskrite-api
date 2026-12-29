using Dapper;
using Microsoft.Extensions.Caching.Memory;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Departments;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class DepartmentProductScopeSqlTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Department_list_counts_picker_and_foreign_assignment_use_actual_product_and_fresh_membership()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new DepartmentRepository(sql.Configuration);
        var a = await repo.CreateAsync(d.ProductAId, d.ManagerAUserId, new() { Name = "Visible A" });
        var b = await repo.CreateAsync(d.ProductBId, d.OutsiderBUserId, new() { Name = "SECRET_B" });
        await c.ExecuteAsync("""
            INSERT Department_Users(Department_ID,User_ID,Role,Joined_Date,Is_Deleted)
            VALUES(@a,@member,'Member',GETDATE(),0),(@b,@outsider,'Member',GETDATE(),0)
            """, new { a, b, member = d.MemberAUserId, outsider = d.OutsiderBUserId });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var access = new ProductAccessService(sql.Configuration);
        var members = new DepartmentMemberRepository(sql.Configuration);
        DepartmentAccessGuard Guard(int id) => new(new User(id), access, repo);
        // Only denied mutations: audit/billing must never be reached.
        DepartmentService Service(int id)
            => new(new User(id), Guard(id), repo, new DepartmentCategoryRepository(sql.Configuration), members, null!, null!);
        DepartmentMemberService Members(int id) => new(Guard(id), repo, members, null!);
        var own = await Service(d.MemberAUserId).ListAsync(d.ProductAId, 1, 10);
        Assert.True(own.Succeeded);
        Assert.Equal(1, own.Value!.Total);
        Assert.Equal(a, Assert.Single(own.Value.Items).id);
        var users = await Members(d.MemberAUserId).GetUsersAsync(d.ProductAId, a);
        Assert.True(users.Succeeded);
        Assert.Equal(d.MemberAUserId, Assert.Single(users.Value!).userId);
        Assert.Equal(OperationErrorType.Forbidden, (await Service(d.MemberAUserId).ListAsync(d.ProductBId, 1, 10)).ErrorType);
        Assert.Equal(OperationErrorType.NotFound, (await Members(d.MemberAUserId).GetUsersAsync(d.ProductAId, b)).ErrorType);
        var before = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM Department_Users WHERE Department_ID IN @ids",
            new { ids = new[] { a, b } });
        var foreignUser = await Members(d.ManagerAUserId).AddUserAsync(d.ProductAId, a, new() { UserId = d.OutsiderBUserId });
        Assert.False(foreignUser.Succeeded);
        var foreignDepartment = await Members(d.ManagerAUserId).AddUserAsync(d.ProductAId, b, new() { UserId = d.MemberAUserId });
        Assert.Equal(OperationErrorType.NotFound, foreignDepartment.ErrorType);
        Assert.Equal(
            before,
            await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Department_Users WHERE Department_ID IN @ids",
                new { ids = new[] { a, b } }));
        await c.ExecuteAsync(
            "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
            new { p = d.ProductAId, u = d.MemberAUserId });
        Assert.Equal(OperationErrorType.Forbidden, (await Members(d.MemberAUserId).GetUsersAsync(d.ProductAId, a)).ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, (await Service(d.MemberAUserId).ListAsync(d.ProductAId, 1, 10)).ErrorType);
    }

    private sealed class User(int id) : ICurrentUserService
    {
        public int UserId => id;
        public bool IsAuthenticated => true;
    }
}
