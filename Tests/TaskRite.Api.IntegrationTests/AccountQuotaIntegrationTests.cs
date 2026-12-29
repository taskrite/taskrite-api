using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Products;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "Quota")]
public sealed class AccountQuotaIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _sql;
    public AccountQuotaIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    [Fact]
    public async Task Last_seat_has_one_concurrent_winner_and_replay_cannot_consume_another_seat()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        var d = f.Data;
        var a = await f.InviteAsync(d.ProductAId, d.MemberAUserId);
        var b = await f.InviteAsync(d.ProductAId, d.ViewerAUserId);
        var results = await Task.WhenAll(f.AcceptAsync(a, d.ProductAId, d.MemberAUserId), f.AcceptAsync(b, d.ProductAId, d.ViewerAUserId));
        Assert.Single(results.Where(x => x));
        Assert.Equal(2, await f.SeatsAsync(f.AccountA));
        var winner = results[0] ? (Invite: a, User: d.MemberAUserId) : (Invite: b, User: d.ViewerAUserId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Invitations.AcceptInvitationAsync(
            winner.Invite,
            d.ProductAId,
            winner.User));
        Assert.Equal(2, await f.SeatsAsync(f.AccountA));
    }

    [Fact]
    public async Task Same_user_in_two_products_uses_one_account_seat_and_rejoin_keeps_it()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        var d = f.Data;
        var product = await f.NewProductAsync();
        var a = await f.InviteAsync(d.ProductAId, d.MemberAUserId);
        var b = await f.InviteAsync(product, d.MemberAUserId);
        Assert.All(
            await Task.WhenAll(f.AcceptAsync(a, d.ProductAId, d.MemberAUserId), f.AcceptAsync(b, product, d.MemberAUserId)),
            Assert.True);
        Assert.Equal(2, await f.SeatsAsync(f.AccountA));
        Assert.True(await f.Members.SoftDeleteTeamMemberAsync(d.ProductAId, d.MemberAUserId));
        var again = await f.InviteAsync(d.ProductAId, d.MemberAUserId);
        Assert.True(await f.AcceptAsync(again, d.ProductAId, d.MemberAUserId));
        Assert.Equal(2, await f.SeatsAsync(f.AccountA));
    }

    [Fact]
    public async Task Membership_write_failure_rolls_back_seat_product_membership_and_invitation()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        var d = f.Data;
        var invite = await f.InviteAsync(d.ProductAId, d.ViewerAUserId);
        await using var c = await _sql.OpenConnectionAsync();
        var trigger = "QuotaFailure_" + Guid.NewGuid().ToString("N");
        await c.ExecuteAsync($"""
            CREATE TRIGGER dbo.[{trigger}] ON dbo.Product_Users AFTER INSERT AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE User_ID={d.ViewerAUserId}) THROW 51000,
                'Synthetic quota rollback fixture',1;
            END
            """);
        try
        {
            await Assert.ThrowsAsync<SqlException>(() => f.Invitations.AcceptInvitationAsync(invite, d.ProductAId, d.ViewerAUserId));
            Assert.Equal(1, await f.SeatsAsync(f.AccountA));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Product_Users WHERE Product_ID=@p AND User_ID=@u",
                    new { p = d.ProductAId, u = d.ViewerAUserId }));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>("SELECT Status FROM dbo.Product_Invitations WHERE Invitation_ID=@invite", new { invite }));
        }
        finally
        {
            await c.ExecuteAsync($"DROP TRIGGER dbo.[{trigger}]");
        }
    }

    [Fact]
    public async Task Different_accounts_have_independent_last_seats()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        var d = f.Data;
        var a = await f.InviteAsync(d.ProductAId, d.MemberAUserId);
        var b = await f.InviteAsync(d.ProductBId, d.ViewerAUserId, d.OutsiderBUserId);
        Assert.All(
            await Task.WhenAll(f.AcceptAsync(a, d.ProductAId, d.MemberAUserId), f.AcceptAsync(b, d.ProductBId, d.ViewerAUserId)),
            Assert.True);
        Assert.Equal(2, await f.SeatsAsync(f.AccountA));
        Assert.Equal(2, await f.SeatsAsync(f.AccountB));
    }

    [Fact]
    public async Task New_user_invitation_race_commits_only_one_complete_account_membership()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        var d = f.Data;
        var names = new[] { "new_a_" + Guid.NewGuid().ToString("N")[..20], "new_b_" + Guid.NewGuid().ToString("N")[..20] };
        var invites = new List<InvitationCreateResult>();
        foreach (var name in names)
            invites.Add(await f.CreateInvitationAsync(d.ProductAId, null, name + "@fixture.invalid"));
        var results = await Task.WhenAll(invites.Select(async (invite, i) =>
        {
            try
            {
                return await f.Invitations.CreateInvitedUserAndAcceptInvitationAsync(
                    invite.Token,
                    new() { Token = invite.Token, Username = names[i], Password = "synthetic", Name = "Fixture", Surname = "User" },
                    "synthetic-hash");
            }
            catch (AccountQuotaExceededException)
            {
                return 0;
            }
        }));
        Assert.Single(results.Where(id => id > 0));
        f.ExtraUsers.AddRange(results.Where(id => id > 0));
        Assert.Equal(2, await f.SeatsAsync(f.AccountA));
        await using var c = await _sql.OpenConnectionAsync();
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE Username IN @names", new { names }));
    }

    [Fact]
    public async Task Product_count_is_enforced_inside_transaction_under_concurrent_creation()
    {
        await using var f = await QuotaFixture.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        await c.ExecuteAsync(
            "UPDATE dbo.PlanFeatures SET LimitValue=2 WHERE PlanId=@plan AND FeatureKey='MaxProducts'",
            new { plan = f.Plan });
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                return await f.NewProductAsync();
            }
            catch (AccountQuotaExceededException)
            {
                return 0;
            }
        }));
        Assert.Single(results.Where(id => id > 0));
        Assert.Equal(2, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Products WHERE AccountId=@id", new { id = f.AccountA }));
    }
}

internal sealed class QuotaFixture : IAsyncDisposable
{
    private readonly SqlServerIntegrationFixture _sql;
    private readonly List<int> _invitations = new();
    private readonly List<int> _products = new();
    public List<int> ExtraUsers { get; } = new();
    public TenantIsolationSqlFixture Data { get; private set; } = null!;
    public ProductRepository Repository { get; private set; } = null!;
    public ProductMemberRepository Members { get; private set; } = null!;
    public ProductInvitationRepository Invitations { get; private set; } = null!;
    public int AccountA { get; private set; }
    public int AccountB { get; private set; }
    public int Plan { get; private set; }
    private QuotaFixture(SqlServerIntegrationFixture sql) => _sql = sql;

    public static async Task<QuotaFixture> CreateAsync(SqlServerIntegrationFixture sql)
    {
        var f = new QuotaFixture(sql) { Data = await TenantIsolationSqlFixture.CreateAsync(sql) };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = sql.ConnectionString,
                ["Deployment:Mode"] = "SaaS"
            })
            .Build();
        f.Repository = new ProductRepository(config, NullLogger<ProductRepository>.Instance);
        f.Members = new ProductMemberRepository(config);
        f.Invitations = new ProductInvitationRepository(config);
        await using var c = await sql.OpenConnectionAsync();
        f.AccountA = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@id", new { id = f.Data.ProductAId });
        f.AccountB = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@id", new { id = f.Data.ProductBId });
        f.Plan = await InstallPlanAsync(c, new[] { f.AccountA, f.AccountB });
        await c.ExecuteAsync(
            "DELETE dbo.Product_Users WHERE Product_ID=@id AND User_ID IN @users",
            new { id = f.Data.ProductAId, users = new[] { f.Data.MemberAUserId, f.Data.ViewerAUserId } });
        return f;
    }

    public static async Task<int> InstallPlanAsync(SqlConnection c, int[] accounts)
    {
        var code = "test_" + Guid.NewGuid().ToString("N");
        var plan = await c.ExecuteScalarAsync<int>("""
            INSERT dbo.Plans(Code,Name,PriceMonthlyDecimal,Currency)
            VALUES(@code,'Fixture',0,'TRY');
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { code });
        await c.ExecuteAsync("""
            INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue)
            VALUES(@plan,'MaxUsers',1,2),(@plan,'MaxProducts',1,5)
            """, new { plan });
        foreach (var account in accounts)
            await c.ExecuteAsync(
                "INSERT dbo.Subscriptions(AccountId,PlanId,Status) VALUES(@account,@plan,'active')",
                new { account, plan });
        return plan;
    }

    public async Task<int> InviteAsync(int product, int user, int? inviter = null)
    {
        await using var c = await _sql.OpenConnectionAsync();
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@user", new { user });
        return (await CreateInvitationAsync(product, user, email!, inviter)).InvitationId;
    }

    public async Task<InvitationCreateResult> CreateInvitationAsync(int product, int? user, string email, int? inviter = null)
    {
        var result = await Invitations.CreateInvitationAsync(
            new() { product_id = product, invited_email = email },
            user,
            inviter ?? Data.ManagerAUserId,
            "Developer",
            Guid.NewGuid().ToString("N"),
            DateTime.UtcNow.AddDays(1));
        _invitations.Add(result.InvitationId);
        return result;
    }

    public async Task<bool> AcceptAsync(int invite, int product, int user)
    {
        try
        {
            await Invitations.AcceptInvitationAsync(invite, product, user);
            return true;
        }
        catch (AccountQuotaExceededException)
        {
            return false;
        }
    }

    public async Task<int> SeatsAsync(int account)
    {
        await using var c = await _sql.OpenConnectionAsync();
        return await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(DISTINCT UserId)
            FROM dbo.AccountUsers
            WHERE AccountId=@account AND IsDeleted=0
            """, new { account });
    }

    public async Task<int> NewProductAsync()
    {
        var result = await Repository.CreateProductAsync(new() { name = "Quota product", status = 1 }, Data.ManagerAUserId, AccountA);
        lock (_products)
            _products.Add(result.product.id);
        return result.product.id;
    }

    public async ValueTask DisposeAsync()
    {
        await using var c = await _sql.OpenConnectionAsync();
        await c.ExecuteAsync("DELETE dbo.Product_Invitations WHERE Invitation_ID IN @ids", new { ids = _invitations });
        foreach (var id in _products)
            await c.ExecuteAsync("""
                DELETE dbo.Department_Users
                WHERE Department_ID IN (SELECT ID FROM dbo.Departments WHERE Product_ID=@id);
                DELETE dbo.Departments
                WHERE Product_ID=@id;
                DELETE dbo.ProductColumns
                WHERE ProductId=@id;
                DELETE dbo.Product_Users
                WHERE Product_ID=@id;
                DELETE dbo.Products
                WHERE ID=@id
                """, new { id });
        foreach (var user in ExtraUsers)
            await c.ExecuteAsync("""
                DELETE dbo.Product_Users
                WHERE User_ID=@user;
                DELETE dbo.AccountUsers
                WHERE UserId=@user;
                DELETE dbo.Principals
                WHERE User_ID=@user;
                DELETE dbo.User_Profiles
                WHERE User_ID=@user;
                DELETE dbo.Users
                WHERE ID=@user
                """, new { user });
        await c.ExecuteAsync("""
            DELETE dbo.Subscriptions
            WHERE PlanId=@Plan;
            DELETE dbo.PlanFeatures
            WHERE PlanId=@Plan;
            DELETE dbo.Plans
            WHERE Id=@Plan
            """, new { Plan });
        await Data.DisposeAsync();
    }
}
