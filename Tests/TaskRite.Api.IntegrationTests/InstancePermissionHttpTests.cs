using System.Net;
using System.Net.Http.Json;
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
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Identity;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class InstancePermissionHttpTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    [Trait("Category", "HttpIntegration")]
    public async Task Product_creator_CTO_is_denied_and_explicit_grant_revocation_rejects_the_same_JWT()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        b.Configuration.Sources.Clear();
        b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = sql.ConnectionString,
            ["Deployment:Mode"] = "Enterprise",
            ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
            ["Jwt:Issuer"] = "taskrite-tests",
            ["Jwt:Audience"] = "taskrite-tests"
        });
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        b.Services.AddTaskRiteAuthentication(b.Configuration);
        b.Services.AddTaskRiteControllers().AddApplicationPart(typeof(UserManagementController).Assembly);
        b.Services.AddHttpContextAccessor();
        b.Services.AddSingleton<IAuthSessionValidator, AuthSessionValidator>();
        b.Services.AddScoped<ICurrentUserService, CurrentUserService>();
        b.Services.AddScoped<IUserManagementRepository>(_ => InstancePermissionSqlTests.Users(sql));
        b.Services.AddScoped<IUserManagementService, UserManagementService>();
        var mode = DeploymentMode.Enterprise;
        b.Services.AddSingleton(InterfaceStub.Make<IEntitlementService>((n, a) => n == "get_Mode"
            ? mode
            : throw new InvalidOperationException(n)));
        b.Services.AddSingleton(InterfaceStub.Make<IUserManagementEmailSender>((n, a) =>
            throw new InvalidOperationException("SMTP forbidden")));
        await using var app = b.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            var refresh = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
            var session = await new AuthRepository(app.Configuration).CreateRefreshTokenAsync(
                d.ManagerAUserId,
                new RefreshTokenFingerprintPolicy(app.Configuration).ForWrite(refresh),
                DateTime.Now.AddDays(1),
                "taskrite-tests");
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(
                    app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            using (var anonymous = await client.GetAsync("/api/user-management/users/access"))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            async Task Access(bool expected, string query = "")
            {
                using var response = await client.GetAsync("/api/user-management/users/access" + query);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Single(body.RootElement.EnumerateObject());
                Assert.Equal(expected, body.RootElement.GetProperty("canManageUsers").GetBoolean());
            }
            client.DefaultRequestHeaders.Authorization = new(
                "Bearer",
                new JwtTokenService(app.Configuration).GenerateAccessToken(d.ManagerAUserId, d.ManagerAUsername, "user", session));
            const string route = "/api/user-management/users";
            await Access(false);
            await c.ExecuteAsync("""
                INSERT dbo.Enterprise_UserManagement_Grants(UserId,IsEnabled,GrantedByOperator,ChangeReason)
                VALUES(@u,1,'owned-http-test','other synthetic user')
                """, new { u = d.MemberAUserId });
            await Access(false, "?userId=" + d.MemberAUserId);
            await c.ExecuteAsync("DELETE dbo.Enterprise_UserManagement_Grants WHERE UserId=@u", new { u = d.MemberAUserId });
            using (var denied = await client.GetAsync(route))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var denied = await client.PutAsJsonAsync(
                route + "/" + d.MemberAUserId,
                new { mail = "fixture@example.invalid", name = "Denied", surname = "Denied" }))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var denied = await client.PostAsync(route + "/" + d.MemberAUserId + "/reset-password", null))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            await c.ExecuteAsync("""
                INSERT dbo.Enterprise_UserManagement_Grants(UserId,IsEnabled,GrantedByOperator,ChangeReason)
                VALUES(@u,1,'owned-http-test','synthetic allowlist')
                """, new { u = d.ManagerAUserId });
            using (var allowed = await client.GetAsync(route))
                Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            await Access(true);
            mode = DeploymentMode.SaaS;
            await Access(false);
            mode = DeploymentMode.Enterprise;
            await c.ExecuteAsync(
                "UPDATE dbo.Enterprise_UserManagement_Grants SET IsEnabled=0 WHERE UserId=@u",
                new { u = d.ManagerAUserId });
            using (var denied = await client.GetAsync(route))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            await Access(false);
        }
        finally
        {
            await c.ExecuteAsync(
                "DELETE dbo.Enterprise_UserManagement_Grants WHERE UserId IN(@u,@other)",
                new { u = d.ManagerAUserId, other = d.MemberAUserId });
            await app.StopAsync();
        }
    }
}
