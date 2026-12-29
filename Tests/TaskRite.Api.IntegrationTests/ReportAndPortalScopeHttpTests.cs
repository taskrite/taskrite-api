using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.CustomerTicketing;
using TaskRite.Api.Infrastructure.Identity;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class ReportAndPortalScopeHttpTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Real_JWT_reports_A_B_AB_None_and_foreign_child_mutation_obey_product_scope()
    {
        await using var data = await CustomerPortalSqlTests.Data.Create(sql);
        var d = data.Tenant;
        await d.AddProductMembershipAsync(d.ProductBId, d.MemberAUserId);
        await using var c = await sql.OpenConnectionAsync();
        await c.ExecuteAsync("DELETE dbo.Product_Users WHERE Product_ID=@p AND User_ID=@u", new { p = d.ProductAId, u = d.ViewerAUserId });
        await using var host = await Host.Create(sql);
        async Task Check(int user, string name, int product, HttpStatusCode status)
        {
            using var client = await host.Client(user, name);
            var before = host.FeatureChecks;
            using var response = await client.GetAsync($"/api/products/{product}/customer-ticketing/report");
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal(status, response.StatusCode);
            if (status != HttpStatusCode.OK)
            {
                Assert.Equal(before, host.FeatureChecks);
                Assert.DoesNotContain("SECRET_B", body);
                Assert.DoesNotContain("VISIBLE_A", body);
                Assert.DoesNotContain("customers", body);
            }
            else
            {
                Assert.DoesNotContain(data.HashA, body);
                Assert.DoesNotContain(data.HashB, body);
                using var json = JsonDocument.Parse(body);
                Assert.Single(json.RootElement.GetProperty("customers").EnumerateArray());
                Assert.Single(json.RootElement.GetProperty("tickets").EnumerateArray());
            }
        }
        var beforeRows = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.CustomerTicketMessages WHERE TicketId IN @ids",
            new { ids = new[] { data.TicketA, data.TicketB } });
        await Check(d.ManagerAUserId, d.ManagerAUsername, d.ProductAId, HttpStatusCode.OK);
        await Check(d.ManagerAUserId, d.ManagerAUsername, d.ProductBId, HttpStatusCode.Forbidden);
        await Check(d.OutsiderBUserId, d.OutsiderBUsername, d.ProductBId, HttpStatusCode.OK);
        await Check(d.OutsiderBUserId, d.OutsiderBUsername, d.ProductAId, HttpStatusCode.Forbidden);
        await Check(d.MemberAUserId, d.MemberAUsername, d.ProductAId, HttpStatusCode.OK);
        await Check(d.MemberAUserId, d.MemberAUsername, d.ProductBId, HttpStatusCode.OK);
        await Check(d.ViewerAUserId, d.ViewerAUsername, d.ProductAId, HttpStatusCode.Forbidden);
        await Check(d.ViewerAUserId, d.ViewerAUsername, d.ProductBId, HttpStatusCode.Forbidden);
        using (var client = await host.Client(d.ManagerAUserId, d.ManagerAUsername))
        {
            using var swap = await client.GetAsync($"/api/products/{d.ProductAId}/customer-ticketing/report?productId={d.ProductBId}");
            Assert.Equal(HttpStatusCode.OK, swap.StatusCode);
            Assert.DoesNotContain("SECRET_B", await swap.Content.ReadAsStringAsync());
            using var mutation = await client.PostAsJsonAsync(
                $"/api/products/{d.ProductAId}/customer-ticketing/tickets/{data.TicketB}/messages",
                new { messageBody = "MUST_NOT_PERSIST" });
            Assert.Equal(HttpStatusCode.NotFound, mutation.StatusCode);
        }
        await c.ExecuteAsync(
            "UPDATE dbo.Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
            new { p = d.ProductBId, u = d.MemberAUserId });
        await Check(d.MemberAUserId, d.MemberAUsername, d.ProductBId, HttpStatusCode.Forbidden);
        await Check(d.MemberAUserId, d.MemberAUsername, d.ProductAId, HttpStatusCode.OK);
        Assert.Equal(
            beforeRows,
            await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.CustomerTicketMessages WHERE TicketId IN @ids",
                new { ids = new[] { data.TicketA, data.TicketB } }));
        Assert.Equal(0, host.Emails);
    }

    [Fact]
    public async Task Opaque_portal_key_cannot_cross_customer_product_or_reappear_after_rotation()
    {
        await using var d = await CustomerPortalSqlTests.Data.Create(sql);
        await using var host = await Host.Create(sql);
        using var client = host.Anonymous();
        await using var c = await sql.OpenConnectionAsync();
        var portal = "/api/customer-ticket-portal/" + d.KeyA;
        using (var response = await client.GetAsync(portal))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("INTERNAL_CANARY", body);
            Assert.DoesNotContain("SECRET_B", body);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(1, json.RootElement.GetProperty("tickets")[0].GetProperty("messageCount").GetInt32());
            // The portal must not expose sequential ticket/message/customer/product ids.
            Assert.False(json.RootElement.GetProperty("tickets")[0].TryGetProperty("id", out _));
            Assert.False(json.RootElement.GetProperty("tickets")[0].GetProperty("messages")[0].TryGetProperty("id", out _));
            Assert.False(json.RootElement.GetProperty("customer").TryGetProperty("id", out _));
            Assert.False(json.RootElement.GetProperty("customer").TryGetProperty("productId", out _));
        }
        var foreign = await d.Ticket(d.Tenant.ProductBId, d.CustomerA, "LEGACY_FOREIGN");
        foreach (var id in new[] { d.TicketB, foreign })
        {
            using var response = await client.PostAsJsonAsync(
                portal + "/tickets/" + id + "/messages",
                new { messageBody = "MUST_NOT_PERSIST" });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.CustomerTicketMessages WHERE TicketId IN @ids",
                new { ids = new[] { d.TicketB, foreign } }));
        using (var response = await client.PostAsJsonAsync(
            portal + "/tickets",
            new { subject = "Owned", description = "Public", productId = d.Tenant.ProductBId, customerId = d.CustomerB }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.TryGetProperty("id", out _));
            Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("key").GetString()));
            Assert.Equal(
                d.Tenant.ProductAId,
                await c.ExecuteScalarAsync<int>(
                    "SELECT ProductId FROM dbo.CustomerTickets WHERE CustomerId=@customer AND Subject=N'Owned'",
                    new { customer = d.CustomerA }));
        }
        using (var response = await client.PostAsJsonAsync(
            portal + "/tickets/" + d.TicketA + "/messages",
            new { messageBody = "Public reply" }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("INTERNAL_CANARY", await response.Content.ReadAsStringAsync());
        }
        var before = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.CustomerTickets WHERE CustomerId=@id",
            new { id = d.CustomerA });
        await new CustomerTicketCustomerRepository(sql.Configuration).UpdateCustomerAccessKeyAsync(
            d.Tenant.ProductAId,
            d.CustomerA,
            d.Tenant.ManagerAUserId,
            CustomerPortalAccessKey.Hash(Guid.NewGuid().ToString("N")));
        using (var response = await client.GetAsync(portal))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await client.PostAsJsonAsync(portal + "/tickets", new { subject = "Denied", description = "Denied" }))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await client.GetAsync("/api/customer-ticket-portal/not-a-portal-credential"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(
            before,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CustomerTickets WHERE CustomerId=@id", new { id = d.CustomerA }));
        Assert.Equal(0, host.Emails);
    }

    private sealed class Host : IAsyncDisposable
    {
        private WebApplication app = null!;
        public int FeatureChecks, Emails;

        public static async Task<Host> Create(SqlServerIntegrationFixture sql)
        {
            var host = new Host();
            var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
            b.Configuration.Sources.Clear();
            b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = sql.ConnectionString,
                ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:Issuer"] = "taskrite-tests",
                ["Jwt:Audience"] = "taskrite-tests"
            });
            b.Logging.ClearProviders();
            b.WebHost.UseUrls("http://127.0.0.1:0");
            b.Services.AddTaskRiteAuthentication(b.Configuration);
            b.Services.AddTaskRiteControllers().AddApplicationPart(typeof(CustomerTicketingController).Assembly);
            b.Services.AddMemoryCache();
            b.Services.AddHttpContextAccessor();
            b.Services.AddSingleton<IAuthSessionValidator, AuthSessionValidator>();
            b.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            b.Services.AddScoped<IProductAccessService, ProductAccessService>();
            b.Services.AddScoped<ICustomerTicketingRepository, CustomerTicketingRepository>();
            b.Services.AddScoped<ICustomerTicketingService, CustomerTicketingService>();
            b.Services.AddScoped<ICustomerTicketPortalService, CustomerTicketPortalService>();
            b.Services.AddScoped<ICustomerTicketCustomerRepository, CustomerTicketCustomerRepository>();
            b.Services.AddScoped<ICustomerTicketPortalRepository, CustomerTicketPortalRepository>();
            b.Services.AddScoped<ICustomerTicketCustomerService, CustomerTicketCustomerService>();
            b.Services.AddScoped<CustomerTicketOperationsAccess>();
            b.Services.AddScoped<CustomerPortalAccess>();
            b.Services.AddScoped<CustomerTicketEmailNotifier>();
            b.Services.AddSingleton(InterfaceStub.Make<IBillingService>((name, args) =>
            {
                if (name != "CheckProductAccountFeatureAsync")
                    throw new InvalidOperationException(name);
                host.FeatureChecks++;
                return Task.FromResult(new BillingFeatureCheck(true, "Customer_Ticket", null));
            }));
            b.Services.AddSingleton(InterfaceStub.Make<IEmailDispatcher>((name, args) =>
            {
                host.Emails++;
                throw new InvalidOperationException("Real email is forbidden in this host");
            }));
            b.Services.AddSingleton(InterfaceStub.Make<IDistributedRateLimiter>((name, args) =>
                Task.FromResult(RateLimitDecision.Allowed("fixture", "fixture"))));
            host.app = b.Build();
            host.app.UseAuthentication();
            host.app.UseAuthorization();
            host.app.MapControllers();
            await host.app.StartAsync();
            return host;
        }

        public HttpClient Anonymous()
            => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(
                    app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };

        public async Task<HttpClient> Client(int id, string username)
        {
            var refresh = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
            var session = await new AuthRepository(app.Configuration).CreateRefreshTokenAsync(
                id,
                new RefreshTokenFingerprintPolicy(app.Configuration).ForWrite(refresh),
                DateTime.Now.AddDays(1),
                "owned");
            var client = Anonymous();
            client.DefaultRequestHeaders.Authorization = new(
                "Bearer",
                new JwtTokenService(app.Configuration).GenerateAccessToken(id, username, "user", session));
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}

public class InterfaceStub : DispatchProxy
{
    private Func<string, object?[]?, object?> invoke = null!;

    public static T Make<T>(Func<string, object?[]?, object?> callback) where T : class
    {
        var result = Create<T, InterfaceStub>();
        ((InterfaceStub)(object)result).invoke = callback;
        return result;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => invoke(method!.Name, args);
}
