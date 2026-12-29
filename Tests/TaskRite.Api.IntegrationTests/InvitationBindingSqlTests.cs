using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Products;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>An invitation reaches the account of the invited address, but only after that address is verified.</summary>
public sealed class InvitationBindingSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verifying_the_address_makes_an_open_invitation_visible_and_acceptable(bool registeredBeforeInvitation)
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var invitations = new ProductInvitationRepository(fixture.Configuration);
        var email = await UnverifyAsync(sql, data.OutsiderBUserId);
        try
        {
            var invitation = await InviteAsync(invitations, data, email, registeredBeforeInvitation ? data.OutsiderBUserId : null);
            Assert.Empty(await invitations.GetMyInvitationsAsync(data.OutsiderBUserId));
            Assert.Null((await invitations.GetInvitationProcessInfoAsync(invitation.InvitationId))!.InvitedUserId);

            await VerifyAsync(sql, data.OutsiderBUserId);

            Assert.Equal(invitation.InvitationId, Assert.Single(await invitations.GetMyInvitationsAsync(data.OutsiderBUserId)).id);
            await invitations.AcceptInvitationAsync(invitation.InvitationId, data.ProductAId, data.OutsiderBUserId);
            Assert.True(
                await new ProductMemberRepository(fixture.Configuration).ActiveTeamMemberExistsAsync(
                    data.ProductAId,
                    data.OutsiderBUserId));
        }
        finally
        {
            await DeleteInvitationsAsync(sql, data);
        }
    }

    [Theory]
    [InlineData("Token_Expiry=DATEADD(MINUTE,-1,SYSUTCDATETIME())")]
    [InlineData("Status=2")]
    [InlineData("Invited_Email='someone-else@example.invalid'")]
    [InlineData("Invited_User_ID=@member")]
    public async Task Expired_answered_and_foreign_invitations_are_not_bound(string change)
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var invitations = new ProductInvitationRepository(fixture.Configuration);
        var email = await UnverifyAsync(sql, data.OutsiderBUserId);
        try
        {
            var invitation = await InviteAsync(invitations, data, email, invitedUserId: null);
            await sql.ExecuteAsync(
                $"UPDATE dbo.Product_Invitations SET {change} WHERE Invitation_ID=@id",
                new { id = invitation.InvitationId, member = data.MemberAUserId });

            await VerifyAsync(sql, data.OutsiderBUserId);

            Assert.NotEqual(
                data.OutsiderBUserId,
                await sql.ExecuteScalarAsync<int?>(
                    "SELECT Invited_User_ID FROM dbo.Product_Invitations WHERE Invitation_ID=@id",
                    new { id = invitation.InvitationId }));
        }
        finally
        {
            await DeleteInvitationsAsync(sql, data);
        }
    }

    private static async Task<string> UnverifyAsync(SqlConnection sql, int userId)
        => (await sql.ExecuteScalarAsync<string>("""
            UPDATE dbo.Users
            SET IsEmailVerified=0
            WHERE ID=@userId;
            SELECT Mail
            FROM dbo.Users
            WHERE ID=@userId
            """, new { userId }))!;

    private async Task VerifyAsync(SqlConnection sql, int userId)
    {
        var token = Guid.NewGuid().ToString("N");
        await sql.ExecuteAsync("""
            UPDATE dbo.Users
            SET EmailVerificationToken=@token,EmailVerificationTokenExpiry=DATEADD(DAY,1,SYSUTCDATETIME())
            WHERE ID=@userId
            """, new { token, userId });
        Assert.NotNull(await new AuthRepository(fixture.Configuration).ClaimEmailVerificationTokenAsync(token));
    }

    private static Task<InvitationCreateResult> InviteAsync(
        ProductInvitationRepository invitations,
        TenantIsolationSqlFixture data,
        string email,
        int? invitedUserId)
        => invitations.CreateInvitationAsync(new InvitationCreateDto { product_id = data.ProductAId, invited_email = email },
            invitedUserId, data.ManagerAUserId, "Software Developer", Guid.NewGuid().ToString("N"), DateTime.UtcNow.AddDays(1));

    private static Task DeleteInvitationsAsync(SqlConnection sql, TenantIsolationSqlFixture data)
        => sql.ExecuteAsync("DELETE dbo.Product_Invitations WHERE Product_ID=@id", new { id = data.ProductAId });
}
