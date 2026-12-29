using Dapper;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Products;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class InvitationConcurrencyTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Authenticated_accept_and_resend_use_product_gate_before_invitation_row_locks()
    {
        for (var i = 0; i < 5; i++)
        {
            await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
            await using var c = await sql.OpenConnectionAsync();
            var repo = new ProductInvitationRepository(sql.Configuration);
            var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@u", new { u = d.OutsiderBUserId });
            var dto = new InvitationCreateDto
            {
                product_id = d.ProductAId,
                invited_email = email!,
                invited_user_name = "Synthetic",
                role_name = "Software Developer"
            };
            try
            {
                var invite = await repo.CreateInvitationAsync(
                    dto,
                    d.OutsiderBUserId,
                    d.ManagerAUserId,
                    "Software Developer",
                    Guid.NewGuid().ToString("N"),
                    DateTime.UtcNow.AddDays(1));
                var accept = repo.AcceptInvitationAsync(invite.InvitationId, d.ProductAId, d.OutsiderBUserId);
                var resend = repo.CreateInvitationAsync(
                    dto,
                    d.OutsiderBUserId,
                    d.ManagerAUserId,
                    "Software Developer",
                    Guid.NewGuid().ToString("N"),
                    DateTime.UtcNow.AddDays(1));
                await Task.WhenAll(accept, resend).WaitAsync(TimeSpan.FromSeconds(20));
                Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
                    SELECT COUNT(*)
                    FROM dbo.Product_Users
                    WHERE Product_ID=@p AND User_ID=@u AND IS_DELETED=0
                    """, new { p = d.ProductAId, u = d.OutsiderBUserId }));
            }
            finally
            {
                await c.ExecuteAsync("DELETE dbo.Product_Invitations WHERE Product_ID=@p", new { p = d.ProductAId });
            }
        }
    }

    [Fact]
    public async Task Anonymous_signup_accept_and_resend_revalidate_product_inside_the_writer_gate()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new ProductInvitationRepository(sql.Configuration);
        var username = d.RunKey + "_signup";
        var email = username + "@example.invalid";
        var dto = new InvitationCreateDto
        {
            product_id = d.ProductAId,
            invited_email = email,
            invited_user_name = "Synthetic",
            role_name = "Software Developer"
        };
        try
        {
            var token = Guid.NewGuid().ToString("N");
            await repo.CreateInvitationAsync(dto, null, d.ManagerAUserId, "Software Developer", token, DateTime.UtcNow.AddDays(1));
            var accept = repo.CreateInvitedUserAndAcceptInvitationAsync(
                token,
                new() { Token = token, Username = username, Name = "Synthetic", Surname = "Signup" },
                "synthetic-password-hash");
            var resend = repo.CreateInvitationAsync(
                dto,
                null,
                d.ManagerAUserId,
                "Software Developer",
                Guid.NewGuid().ToString("N"),
                DateTime.UtcNow.AddDays(1));
            await Task.WhenAll(accept, resend).WaitAsync(TimeSpan.FromSeconds(20));
            var id = await accept;
            Assert.True(id > 0);
            Assert.Equal(
                1,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Product_Users WHERE Product_ID=@p AND User_ID=@u AND RoleId=5",
                    new { p = d.ProductAId, u = id }));
            Assert.False(await InstancePermissionSqlTests.Users(sql).CanManageInstanceUsersAsync(id));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Product_Invitations WHERE Product_ID=@p", new { p = d.ProductAId });
            var ids = (await c.QueryAsync<int>("SELECT ID FROM dbo.Users WHERE Username=@username", new { username })).ToArray();
            if (ids.Length > 0)
                await c.ExecuteAsync("""
                    DELETE dbo.Product_Users
                    WHERE Product_ID=@p AND User_ID IN @ids;
                    DELETE dbo.Principals
                    WHERE User_ID IN @ids;
                    DELETE dbo.User_Profiles
                    WHERE User_ID IN @ids;
                    DELETE dbo.Users
                    WHERE ID IN @ids
                    """, new { p = d.ProductAId, ids });
        }
    }
}
