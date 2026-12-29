using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "Account")]
public sealed class ProductAccountScopeIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _sql;
    public ProductAccountScopeIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    [Theory]
    [InlineData("selected-b", 200)]
    [InlineData("ambiguous", 409)]
    [InlineData("unauthorized", 403)]
    [InlineData("member-only", 403)]
    [InlineData("single-account", 200)]
    public async Task Product_creation_uses_explicit_authorized_company_or_single_account(string scenario, int expected)
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        await using var c = await _sql.OpenConnectionAsync();
        var accountA = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@id", new { id = d.ProductAId });
        var accountB = await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@id", new { id = d.ProductBId });
        var plan = await QuotaFixture.InstallPlanAsync(c, new[] { accountA, accountB });
        if (scenario is "selected-b" or "ambiguous" or "member-only")
            await c.ExecuteAsync(
                "INSERT dbo.AccountUsers(AccountId,UserId,Role) VALUES(@accountB,@user,@role)",
                new { accountB, user = d.ManagerAUserId, role = scenario == "member-only" ? "member" : "admin" });
        var session = await host.CreateSessionAsync(d.ManagerAUserId, d.ManagerAUsername);
        using var http = host.Http(session.Access);
        if (scenario is "selected-b" or "unauthorized" or "member-only")
            http.DefaultRequestHeaders.Add("X-TaskRite-Account-Id", accountB.ToString());
        var created = 0;
        try
        {
            var response = await http.PostAsJsonAsync("/api/products", new { name = "Scoped product", status = 1 });
            Assert.Equal(expected, (int)response.StatusCode);
            if (expected == 200)
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                created = json.RootElement.GetProperty("product").GetProperty("id").GetInt32();
                Assert.Equal(
                    scenario == "selected-b" ? accountB : accountA,
                    await c.ExecuteScalarAsync<int>("SELECT AccountId FROM dbo.Products WHERE ID=@created", new { created }));
                Assert.Equal(
                    d.ManagerAUserId,
                    await c.ExecuteScalarAsync<int>("SELECT Owner_User_ID FROM dbo.Products WHERE ID=@created", new { created }));
            }
        }
        finally
        {
            if (created != 0)
                await c.ExecuteAsync("""
                    DELETE dbo.ProductColumns
                    WHERE ProductId=@created;
                    DELETE dbo.Product_Users
                    WHERE Product_ID=@created;
                    DELETE dbo.Products
                    WHERE ID=@created
                    """, new { created });
            await c.ExecuteAsync(
                "DELETE dbo.AccountUsers WHERE AccountId=@accountB AND UserId=@user",
                new { accountB, user = d.ManagerAUserId });
            await c.ExecuteAsync("""
                DELETE dbo.Subscriptions
                WHERE PlanId=@plan;
                DELETE dbo.PlanFeatures
                WHERE PlanId=@plan;
                DELETE dbo.Plans
                WHERE Id=@plan
                """, new { plan });
        }
    }
}
