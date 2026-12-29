using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Departments;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.SupportTickets;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class MemberRemovalSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task A_removed_member_loses_every_grant_and_comes_back_without_them()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var members = new ProductMemberRepository(fixture.Configuration);
        var departmentId = await CreateDepartmentAsync(data);
        try
        {
            await GrantEverythingAsync(sql, data, departmentId);

            Assert.True(await members.SoftDeleteTeamMemberAsync(data.ProductAId, data.MemberAUserId));
            Assert.Equal((0, 0, 0), await GrantsAsync(sql, data));

            await InviteAndAcceptAsync(sql, data);
            Assert.True(await members.ActiveTeamMemberExistsAsync(data.ProductAId, data.MemberAUserId));
            Assert.Equal((0, 0, 0), await GrantsAsync(sql, data));
        }
        finally
        {
            await CleanUpAsync(sql, data);
        }
    }

    [Fact]
    public async Task Grants_left_by_an_earlier_version_are_hidden_and_do_not_return_with_a_new_invitation()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var departments = new DepartmentRepository(fixture.Configuration);
        var departmentId = await CreateDepartmentAsync(data);
        try
        {
            await GrantEverythingAsync(sql, data, departmentId);
            await AddToDepartmentAsync(sql, departmentId, data.ManagerAUserId);
            await sql.ExecuteAsync(
                "UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@product AND User_ID=@user",
                new { product = data.ProductAId, user = data.MemberAUserId });

            var listed = Assert.Single((await departments.ListAsync(data.ProductAId, 1, 10, usePagination: true)).Items);
            Assert.Equal(1, listed.userCount);
            Assert.Equal(1, listed.memberCount);
            Assert.Equal(data.ManagerAUserId, Assert.Single(listed.memberPreview).userId);
            Assert.Equal(1, (await departments.GetAuditSnapshotAsync(data.ProductAId, departmentId))!.MemberCount);
            Assert.Equal(
                data.ManagerAUserId,
                Assert.Single(await new DepartmentMemberRepository(fixture.Configuration).GetUsersAsync(departmentId)).userId);

            await InviteAndAcceptAsync(sql, data);
            Assert.Equal((0, 0, 0), await GrantsAsync(sql, data));
        }
        finally
        {
            await CleanUpAsync(sql, data);
        }
    }

    [Fact]
    public async Task The_owner_and_grants_in_other_products_are_left_alone()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var members = new ProductMemberRepository(fixture.Configuration);
        try
        {
            await sql.ExecuteAsync("""
                INSERT dbo.Product_User_Permissions(Product_ID,User_ID,Can_Delete_Tasks) VALUES(@productA,@owner,1),(@productB,@member,1);
                """,
                    new
                    {
                        productA = data.ProductAId,
                        productB = data.ProductBId,
                        owner = data.ManagerAUserId,
                        member = data.MemberAUserId
                    });

            Assert.False(await members.SoftDeleteTeamMemberAsync(data.ProductAId, data.ManagerAUserId));
            Assert.True(await members.SoftDeleteTeamMemberAsync(data.ProductAId, data.MemberAUserId));

            Assert.Equal(
                2,
                await sql.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.Product_User_Permissions WHERE Product_ID IN(@productA,@productB)",
                new { productA = data.ProductAId, productB = data.ProductBId }));
        }
        finally
        {
            await CleanUpAsync(sql, data);
        }
    }

    [Fact]
    public async Task Ticket_history_names_the_primary_department_and_otherwise_the_earliest_one()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var tickets = new SupportTicketCreateRepository(fixture.Configuration);
        var shown = new SupportTicketUserDepartmentRepository(fixture.Configuration);
        var later = await CreateDepartmentAsync(data);
        var earliest = await CreateDepartmentAsync(data);
        var primary = await CreateDepartmentAsync(data);
        async Task AssertDepartmentAsync(int expected)
        {
            Assert.Equal(expected, (await tickets.GetActorContextAsync(data.ProductAId, data.MemberAUserId)).DepartmentId);
            Assert.Equal(expected, (await shown.GetUserDepartmentAsync(data.ProductAId, data.MemberAUserId)).DepartmentId);
        }
        try
        {
            await sql.ExecuteAsync("""
                INSERT dbo.Department_Users(Department_ID,User_ID,Is_Primary,Joined_Date,Is_Deleted)
                VALUES(@later,@user,0,'2026-03-01',0),(@earliest,@user,0,'2026-01-01',0),(@primary,@user,1,'2026-06-01',0);
                """, new { later, earliest, primary, user = data.MemberAUserId });
            await AssertDepartmentAsync(primary);

            await sql.ExecuteAsync("UPDATE dbo.Department_Users SET Is_Primary=0 WHERE Department_ID=@primary", new { primary });
            await AssertDepartmentAsync(earliest);
        }
        finally
        {
            await CleanUpAsync(sql, data);
        }
    }

    private Task<int> CreateDepartmentAsync(TenantIsolationSqlFixture data)
        => new DepartmentRepository(fixture.Configuration).CreateAsync(
            data.ProductAId,
            data.ManagerAUserId,
            new() { Name = "Synthetic " + Guid.NewGuid().ToString("N")[..8] });

    private static Task AddToDepartmentAsync(SqlConnection sql, int departmentId, int userId)
        => sql.ExecuteAsync("""
            INSERT dbo.Department_Users(Department_ID,User_ID,Role,Joined_Date,Is_Deleted)
            VALUES(@departmentId,@userId,'manager',SYSUTCDATETIME(),0)
            """, new { departmentId, userId });

    private static async Task GrantEverythingAsync(SqlConnection sql, TenantIsolationSqlFixture data, int departmentId)
    {
        await sql.ExecuteAsync("""
            INSERT dbo.Product_User_Permissions(Product_ID,User_ID,Can_Delete_Tasks) VALUES(@product,@user,1);
            INSERT dbo.GitLab_User_Permissions(Product_ID,User_ID,Permission_Key,Permission_State)
            VALUES(@product,@user,'gitlab.mr.view','allow');
            """, new { product = data.ProductAId, user = data.MemberAUserId });
        await AddToDepartmentAsync(sql, departmentId, data.MemberAUserId);
        Assert.Equal((1, 1, 1), await GrantsAsync(sql, data));
    }

    private static Task<(int Permissions, int GitLab, int Departments)> GrantsAsync(SqlConnection sql, TenantIsolationSqlFixture data)
        => sql.QuerySingleAsync<(int, int, int)>("""
            SELECT (SELECT COUNT(*) FROM dbo.Product_User_Permissions WHERE Product_ID=@product AND User_ID=@user),
                   (SELECT COUNT(*) FROM dbo.GitLab_User_Permissions WHERE Product_ID=@product AND User_ID=@user),
                   (SELECT COUNT(*) FROM dbo.Department_Users du JOIN dbo.Departments d ON d.ID=du.Department_ID
                    WHERE d.Product_ID=@product AND du.User_ID=@user AND du.Is_Deleted=0)
            """, new { product = data.ProductAId, user = data.MemberAUserId });

    private async Task InviteAndAcceptAsync(SqlConnection sql, TenantIsolationSqlFixture data)
    {
        var invitations = new ProductInvitationRepository(fixture.Configuration);
        var email = await sql.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@user", new { user = data.MemberAUserId });
        var invitation = await invitations.CreateInvitationAsync(
            new InvitationCreateDto { product_id = data.ProductAId, invited_email = email! },
            data.MemberAUserId, data.ManagerAUserId, "Software Developer", Guid.NewGuid().ToString("N"), DateTime.UtcNow.AddDays(1));
        await invitations.AcceptInvitationAsync(invitation.InvitationId, data.ProductAId, data.MemberAUserId);
    }

    private static Task CleanUpAsync(SqlConnection sql, TenantIsolationSqlFixture data)
        => sql.ExecuteAsync("""
            DELETE dbo.Product_Invitations WHERE Product_ID=@product;
            DELETE dbo.GitLab_User_Permissions WHERE Product_ID=@product;
            DELETE du FROM dbo.Department_Users du JOIN dbo.Departments d ON d.ID=du.Department_ID WHERE d.Product_ID=@product;
            DELETE dbo.Departments WHERE Product_ID=@product;
            """, new { product = data.ProductAId });
}
