using System.Data.Common;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Products;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class InvitationTests(TestDatabase test)
{
    private const string Developer = "Software Developer";

    private readonly ProductInvitationRepository _invitations = new(test.Configuration);
    private readonly ProductMemberRepository _members = new(test.Configuration);

    [Fact]
    public async Task Invitations_are_listed_for_the_product_and_for_the_invited_user()
    {
        var product = await test.Data.ProductAsync();
        var (userId, mail) = await UserAsync();
        var invitation = await InviteAsync(product, mail, userId);
        var today = DateTime.UtcNow.AddHours(3).ToString("yyyy-MM-dd");

        var sent = Assert.Single(await _invitations.GetInvitationsAsync(product.Id));
        Assert.Equal((invitation.InvitationId, userId, mail, 0, 5, Developer), (sent.id, sent.invitedUserId, sent.invitedUserEmail, sent.status, sent.roleId, sent.roleName));
        Assert.Matches(@"^\d{4}-\d\d-\d\d$", sent.invitedDate);
        Assert.Null(sent.responseDate);
        var received = Assert.Single(await _invitations.GetMyInvitationsAsync(userId));
        Assert.Equal((invitation.InvitationId, product.Id), (received.id, received.productId));
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d$", received.invitedDate);

        var lookup = await _invitations.GetInvitationByTokenAsync(invitation.Token);
        Assert.Equal((product.Id, mail, Developer, true), (lookup!.ProductId, lookup.Email, lookup.RoleName, lookup.UserExists));
        Assert.Null(await _invitations.GetInvitationByTokenAsync("unknown"));
        Assert.Equal((product.Id, userId, 0), await ProcessInfoAsync(invitation.InvitationId));
        var cancel = await _invitations.GetInvitationCancelInfoAsync(invitation.InvitationId);
        Assert.Equal((product.OwnerUserId, product.Id, 0), (cancel!.InvitedByUserId, cancel.ProductId, cancel.Status));
        Assert.Equal(userId, await _invitations.GetUserIdByEmailAsync(mail.ToUpperInvariant()));
        Assert.Equal(userId, await _invitations.GetUserIdByUsernameAsync(mail.Split('@')[0].ToUpperInvariant()));

        Assert.True(await _invitations.RejectInvitationAsync(invitation.InvitationId));
        sent = Assert.Single(await _invitations.GetInvitationsAsync(product.Id));
        Assert.Equal((2, today), (sent.status, sent.responseDate));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _invitations.AcceptInvitationAsync(invitation.InvitationId, product.Id, userId));
        Assert.False(await _invitations.CancelInvitationAsync(invitation.InvitationId));

        var open = await InviteAsync(product, mail, userId);
        Assert.True(await _invitations.CancelInvitationAsync(open.InvitationId));
        Assert.Equal(invitation.InvitationId, Assert.Single(await _invitations.GetInvitationsAsync(product.Id)).id);
    }

    [Fact]
    public async Task Requests_for_one_address_share_one_pending_invitation()
    {
        var product = await test.Data.ProductAsync();
        var mail = TestData.Unique("new") + "@example.test";
        var created = await Concurrency.TogetherAsync(6, index => InviteAsync(product, index % 2 == 0 ? mail : mail.ToUpperInvariant(), null));
        var id = Assert.Single(created.Select(invitation => invitation.InvitationId).Distinct());
        Assert.Contains(
            await test.Data.ScalarAsync<string>("SELECT Invite_Token FROM dbo.Product_Invitations WHERE Invitation_ID=@id", new { id }),
            created.Select(invitation => invitation.Token));
    }

    [Fact]
    public async Task Invitation_waits_for_other_membership_changes_of_the_product()
    {
        var product = await test.Data.ProductAsync();
        var (userId, mail) = await UserAsync();
        var invitation = await test.WaitsForAsync(Memberships(product.Id), () => InviteAsync(product, mail, userId));
        await test.WaitsForAsync(Memberships(product.Id), async () =>
        {
            await _invitations.AcceptInvitationAsync(invitation.InvitationId, product.Id, userId);
            return true;
        });
        Assert.True(await _members.ActiveTeamMemberExistsAsync(product.Id, userId));
    }

    [Fact]
    public async Task Sender_needs_the_right_to_invite()
    {
        var product = await test.Data.ProductAsync();
        var developer = await test.Data.NewMemberAsync(product.Id);
        var manager = await test.Data.NewMemberAsync(product.Id, roleId: 3);
        var mail = TestData.Unique("new") + "@example.test";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InviteAsync(product, mail, null, developer));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InviteAsync(product, mail, null, manager, "CTO"));

        // The right is checked again when the invitation is accepted.
        var (userId, userMail) = await UserAsync();
        var invitation = await InviteAsync(product, userMail, userId, manager);
        await test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET RoleId=5 WHERE Product_ID=@Id AND User_ID=@manager", new { product.Id, manager });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _invitations.AcceptInvitationAsync(invitation.InvitationId, product.Id, userId));
        Assert.False(await _members.ActiveTeamMemberExistsAsync(product.Id, userId));
    }

    [Fact]
    public async Task Invitation_is_accepted_once()
    {
        var product = await test.Data.ProductAsync();
        var (userId, mail) = await UserAsync();
        await test.Data.ExecuteAsync("DELETE FROM dbo.User_Profiles WHERE User_ID=@userId", new { userId });
        var invitation = await InviteAsync(product, mail, userId);

        Assert.Equal(1, await Concurrency.CountSuccessesAsync<InvalidOperationException>(6, _ => _invitations.AcceptInvitationAsync(invitation.InvitationId, product.Id, userId)));
        Assert.Equal(1, await CountAsync("dbo.Product_Users WHERE Product_ID=@product AND User_ID=@userId", product.Id, userId));
        // The new profile makes up no phone number and no place.
        Assert.Equal(1, await CountAsync("dbo.User_Profiles WHERE User_ID=@userId AND Phone IS NULL AND Location IS NULL AND Description IS NULL", product.Id, userId));
        Assert.Equal((product.Id, userId, 1), await ProcessInfoAsync(invitation.InvitationId));
    }

    [Fact]
    public async Task Answered_invitation_can_no_longer_be_rejected_or_cancelled()
    {
        var product = await test.Data.ProductAsync();
        var (userId, mail) = await UserAsync();
        var invitation = await InviteAsync(product, mail, userId);
        await _invitations.AcceptInvitationAsync(invitation.InvitationId, product.Id, userId);

        Assert.False(await _invitations.RejectInvitationAsync(invitation.InvitationId));
        Assert.Equal((product.Id, userId, 1), await ProcessInfoAsync(invitation.InvitationId));
        Assert.False(await _invitations.CancelInvitationAsync(invitation.InvitationId));
        Assert.Single(await _invitations.GetInvitationsAsync(product.Id));
    }

    [Fact]
    public async Task Address_of_a_deleted_user_belongs_to_nobody()
    {
        var (userId, mail) = await UserAsync();
        await test.Data.ExecuteAsync("UPDATE dbo.Users SET Is_Delete=1 WHERE ID=@userId", new { userId });
        Assert.Null(await _invitations.GetUserIdByEmailAsync(mail));
        var successor = await test.Data.UserAsync(mail.Split('@')[0]);
        Assert.Equal(successor, await _invitations.GetUserIdByEmailAsync(mail));
    }

    [Fact]
    public async Task Invitations_to_different_products_create_one_profile()
    {
        var (userId, mail) = await UserAsync();
        await test.Data.ExecuteAsync("DELETE FROM dbo.User_Profiles WHERE User_ID=@userId", new { userId });
        var products = new[] { await test.Data.ProductAsync(), await test.Data.ProductAsync(), await test.Data.ProductAsync() };
        var invitations = new List<InvitationCreateResult>();
        foreach (var product in products)
            invitations.Add(await InviteAsync(product, mail, userId));

        Assert.Equal(
            3,
            await Concurrency.CountSuccessesAsync<InvalidOperationException>(
                3,
                index => _invitations.AcceptInvitationAsync(invitations[index].InvitationId, products[index].Id, userId)));
        Assert.Equal(1, await CountAsync("dbo.User_Profiles WHERE User_ID=@userId", 0, userId));
    }

    [Fact]
    public async Task Removed_member_returns_without_the_old_grants()
    {
        var product = await test.Data.ProductAsync();
        var (userId, mail) = await UserAsync();
        await test.Data.MemberAsync(product.Id, userId, roleId: 3);
        await test.Data.DepartmentAsync(product.Id, userId);
        await test.Data.ExecuteAsync("INSERT INTO dbo.Product_User_Permissions (Product_ID, User_ID, Can_Delete_Tasks) VALUES (@Id, @userId, 1)", new { product.Id, userId });
        await test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@userId", new { product.Id, userId });

        var invitation = await InviteAsync(product, mail, userId);
        await _invitations.AcceptInvitationAsync(invitation.InvitationId, product.Id, userId);
        Assert.Equal(Developer, (await _members.GetUserRoleAsync(product.Id, userId))!.Role);
        Assert.Equal(0, await CountAsync("dbo.Department_Users WHERE User_ID=@userId AND Is_Deleted=0", 0, userId));
        Assert.Equal(0, await CountAsync("dbo.Product_User_Permissions WHERE User_ID=@userId AND Can_Delete_Tasks=1", 0, userId));
    }

    [Fact]
    public async Task Invitation_link_creates_one_user()
    {
        var product = await test.Data.ProductAsync();
        var name = TestData.Unique("signup");
        var invitation = await InviteAsync(product, name + "@example.test", null);
        Assert.False((await _invitations.GetInvitationByTokenAsync(invitation.Token))!.UserExists);

        Assert.Equal(1, await Concurrency.CountSuccessesAsync<InvalidOperationException>(6, index => SignUpAsync(invitation.Token, $"{name}-{index}")));
        var userId = (await _invitations.GetUserIdByEmailAsync(name + "@example.test"))!.Value;
        Assert.Equal(1, await CountAsync("dbo.Users WHERE Mail=(SELECT Mail FROM dbo.Users WHERE ID=@userId)", 0, userId));
        Assert.True(await _members.ActiveTeamMemberExistsAsync(product.Id, userId));
        Assert.Equal((product.Id, userId, 1), await ProcessInfoAsync(invitation.InvitationId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignUpAsync("unknown", name));
    }

    [Fact]
    public async Task Expired_invitation_cannot_be_used()
    {
        var product = await test.Data.ProductAsync();
        var (userId, mail) = await UserAsync();
        var known = await InviteAsync(product, mail, userId);
        var unknown = await InviteAsync(product, TestData.Unique("new") + "@example.test", null);
        await test.Data.ExecuteAsync("UPDATE dbo.Product_Invitations SET Token_Expiry=@past WHERE Product_ID=@Id", new { product.Id, past = DateTime.UtcNow.AddMinutes(-1) });
        await Assert.ThrowsAsync<InvalidOperationException>(() => _invitations.AcceptInvitationAsync(known.InvitationId, product.Id, userId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignUpAsync(unknown.Token, TestData.Unique("late")));
    }

    [Fact]
    public async Task Invitation_reaches_an_account_whose_address_is_verified_at_the_same_time()
    {
        for (var round = 0; round < 8; round++)
        {
            var product = await test.Data.ProductAsync();
            var (userId, mail) = await UserAsync();
            var token = TestData.Unique("verify");
            await test.Data.ExecuteAsync("""
                UPDATE dbo.Users
                SET IsEmailVerified=0, EmailVerificationToken=@token, EmailVerificationTokenExpiry=@expiry
                WHERE ID=@userId
                """,
                new { userId, token, expiry = DateTime.UtcNow.AddDays(1) });
            await Concurrency.TogetherAsync(2, async index =>
            {
                if (index == 0)
                    await InviteAsync(product, mail, userId);
                else
                    Assert.NotNull(await new AuthRepository(test.Configuration).ClaimEmailVerificationTokenAsync(token));
                return true;
            });
            Assert.Single(await _invitations.GetMyInvitationsAsync(userId));
        }
    }

    /// <summary>Needs Billing/AccountQuotaTransaction.</summary>
    [Fact]
    public async Task Paid_seats_limit_accepted_invitations()
    {
        var saas = new ProductInvitationRepository(test.ConfigurationWith(("Deployment:Mode", "SaaS")));
        var product = await test.Data.ProductAsync();
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Subscriptions (AccountId, PlanId, Status)
            SELECT @AccountId, Id, 'active'
            FROM dbo.Plans
            WHERE Code='free'
            """, new { product.AccountId });
        var invitations = new List<(int Id, int UserId)>();
        for (var i = 0; i < 6; i++)
        {
            var (userId, mail) = await UserAsync();
            invitations.Add(((await InviteAsync(product, mail, userId)).InvitationId, userId));
        }

        // The free plan has five seats and the owner has one of them.
        Assert.Equal(4, await Concurrency.CountSuccessesAsync<AccountQuotaExceededException>(6,
            index => saas.AcceptInvitationAsync(invitations[index].Id, product.Id, invitations[index].UserId)));
        Assert.Equal(5, await CountAsync("dbo.AccountUsers WHERE AccountId=@product AND IsDeleted=0", product.AccountId, 0));

        var signup = await InviteAsync(product, TestData.Unique("new") + "@example.test", null);
        await Assert.ThrowsAsync<AccountQuotaExceededException>(() => saas.CreateInvitedUserAndAcceptInvitationAsync(signup.Token,
            new InvitationSignupDto { Name = "A", Surname = "B", Username = TestData.Unique("seat") }, "hash"));
    }

    private static Func<DbConnection, DbTransaction, Task> Memberships(int productId)
        => async (_, transaction) => Assert.True(await ProductMembershipMutationLock.TryAcquireAsync(transaction, productId, default));

    private async Task<(int UserId, string Mail)> UserAsync()
    {
        var name = TestData.Unique("invited");
        return (await test.Data.UserAsync(name), name + "@example.test");
    }

    private Task<InvitationCreateResult> InviteAsync(TestProduct product, string mail, int? userId, int? senderId = null, string role = Developer)
        => _invitations.CreateInvitationAsync(new InvitationCreateDto { product_id = product.Id, invited_email = mail, invited_user_name = "Guest" },
            userId, senderId ?? product.OwnerUserId, role, Guid.NewGuid().ToString("N"), DateTime.UtcNow.AddDays(1));

    private Task<int> SignUpAsync(string token, string username)
        => _invitations.CreateInvitedUserAndAcceptInvitationAsync(token, new InvitationSignupDto { Token = token, Name = "Alan", Surname = "Turing", Username = username }, "hash");

    private async Task<(int ProductId, int? UserId, int Status)> ProcessInfoAsync(int invitationId)
    {
        var info = (await _invitations.GetInvitationProcessInfoAsync(invitationId))!;
        return (info.ProductId, info.InvitedUserId, info.Status);
    }

    private Task<int> CountAsync(string source, int product, int userId) => test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM " + source, new { product, userId });
}
