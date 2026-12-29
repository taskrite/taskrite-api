using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Billing;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class WorkspaceAccountIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture sql;
    public WorkspaceAccountIntegrationTests(SqlServerIntegrationFixture sql) => this.sql = sql;

    [Fact]
    public async Task Invited_user_bootstrap_is_atomic_independent_and_preserves_memberships()
    {
        await using var host = await RealtimeHost.CreateAsync(sql, accounts: true);
        var d = host.Data;
        await using var c = await sql.OpenConnectionAsync();
        var before = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.Product_Users WHERE User_ID=@u AND IS_DELETED=0",
            new { u = d.MemberAUserId });
        var session = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        using var http = host.Http(session.Access);
        var accountId = 0;
        var productId = 0;
        try
        {
            var list = await http.GetFromJsonAsync<JsonElement>("/api/workspace-accounts");
            Assert.True(list.GetProperty("canCreateCompany").GetBoolean());
            var responses = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => http.PostAsJsonAsync("/api/workspace-accounts", new { name = "Independent company" })));
            Assert.True(responses.Any(r => r.StatusCode == HttpStatusCode.OK), string.Join(" | ", responses.Select(r => r.StatusCode)));
            Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
            var company = await responses.Single(r => r.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonElement>();
            accountId = company.GetProperty("id").GetInt32();
            Assert.Equal(
                HttpStatusCode.Conflict,
                (await http.PostAsJsonAsync("/api/workspace-accounts", new { name = "Repeated" })).StatusCode);
            var limited = await http.PostAsJsonAsync("/api/workspace-accounts", new { name = "Limited" });
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            Assert.Equal(
                "owner",
                await c.ExecuteScalarAsync<string>(
                    "SELECT Role FROM dbo.AccountUsers WHERE AccountId=@accountId AND UserId=@u",
                    new { accountId, u = d.MemberAUserId }));
            Assert.Equal("free", await c.ExecuteScalarAsync<string>("""
                SELECT p.Code
                FROM dbo.Subscriptions s
                JOIN dbo.Plans p ON p.Id=s.PlanId
                WHERE s.AccountId=@accountId
                """, new { accountId }));
            Assert.Equal(
                before,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Product_Users WHERE User_ID=@u AND IS_DELETED=0",
                    new { u = d.MemberAUserId }));
            var accountB = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@id", new { id = d.ProductBId });
            http.DefaultRequestHeaders.Add("X-TaskRite-Account-Id", accountB.ToString());
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await http.PostAsJsonAsync("/api/products", new { name = "Denied", status = 1 })).StatusCode);
            http.DefaultRequestHeaders.Remove("X-TaskRite-Account-Id");
            http.DefaultRequestHeaders.Add("X-TaskRite-Account-Id", accountId.ToString());
            var created = await http.PostAsJsonAsync("/api/products", new { name = "Own product", status = 1 });
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var body = await created.Content.ReadFromJsonAsync<JsonElement>();
            productId = body.GetProperty("product").GetProperty("id").GetInt32();
            Assert.Equal(
                accountId,
                await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@productId", new { productId }));
            await c.ExecuteAsync(
                "UPDATE dbo.AccountUsers SET Role='member' WHERE AccountId=@accountId AND UserId=@u",
                new { accountId, u = d.MemberAUserId });
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await http.PostAsJsonAsync("/api/products", new { name = "Demoted", status = 1 })).StatusCode);
        }
        finally
        {
            if (productId > 0)
                await c.ExecuteAsync("""
                    DELETE dbo.ProductColumns
                    WHERE ProductId=@productId;
                    DELETE dbo.Product_Users
                    WHERE Product_ID=@productId;
                    DELETE dbo.Products
                    WHERE ID=@productId
                    """, new { productId });
            if (accountId > 0)
                await c.ExecuteAsync("""
                    DELETE dbo.Subscriptions
                    WHERE AccountId=@accountId;
                    DELETE dbo.AccountUsers
                    WHERE AccountId=@accountId;
                    DELETE dbo.Accounts
                    WHERE Id=@accountId
                    """, new { accountId });
        }
    }

    [Fact]
    public async Task Existing_owner_cannot_multiply_free_companies_and_invalid_names_do_not_write()
    {
        await using var host = await RealtimeHost.CreateAsync(sql, accounts: true);
        var d = host.Data;
        var token = await host.CreateSessionAsync(d.ManagerAUserId, d.ManagerAUsername);
        using var http = host.Http(token.Access);
        var list = await http.GetFromJsonAsync<JsonElement>("/api/workspace-accounts");
        Assert.False(list.GetProperty("canCreateCompany").GetBoolean());
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await http.PostAsJsonAsync("/api/workspace-accounts", new { name = "Another company" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/workspace-accounts", new { name = "" })).StatusCode);
        using var anonymous = new HttpClient { BaseAddress = http.BaseAddress };
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync("/api/workspace-accounts", new { name = "Anonymous" })).StatusCode);
    }

    [Fact]
    public async Task Enterprise_does_not_offer_or_execute_saas_bootstrap()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Deployment:Mode"] = "Enterprise" })
            .Build();
        var repo = new WorkspaceAccountRepository(config);
        Assert.False((await repo.GetAsync(1)).CanCreateCompany);
        Assert.False((await repo.CreateAsync(1, "Company")).Succeeded);
    }
}
