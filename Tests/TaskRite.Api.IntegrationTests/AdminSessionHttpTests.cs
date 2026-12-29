using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Admin;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Admin;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.ForgotPassword;
using TaskRite.Api.Infrastructure.Security.RateLimiting;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class AdminSessionHttpTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Real_admin_HTTP_rotation_reuse_logout_and_independent_device()
    {
        await using var host = await Host.Create(sql);
        await using var c = await sql.OpenConnectionAsync();
        var name = "test_http_" + Guid.NewGuid().ToString("N");
        const string password = "Synthetic-admin-password-1!";
        var id = await c.ExecuteScalarAsync<int>("""
            INSERT dbo.System_Admin_Users(Username,Email,DisplayName,PasswordHash)
            VALUES(@name,@email,'Synthetic',@hash);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { name, email = name + "@example.invalid", hash = PasswordHasher.HashPassword(password) });
        using var http = host.Client();
        async Task<(JsonElement Body, string Refresh)> Post(string route, object body)
        {
            var response = await http.PostAsJsonAsync(route, body);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(
                json.TryGetProperty("refreshToken", out _)); // The production contract intentionally hides the raw refresh value from JSON.
            const string prefix = "taskrite_admin_refresh_token=";
            var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie").Where(x => x.StartsWith(prefix, StringComparison.Ordinal)));
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
            return (json, Uri.UnescapeDataString(cookie.Split(';', 2)[0][prefix.Length..]));
        }
        try
        {
            var first = await Post("api/admin/auth/login", new { usernameOrEmail = name, password });
            var second = await Post("api/admin/auth/login", new { usernameOrEmail = name, password });
            var rotated = await Post("api/admin/auth/refresh", new { refreshToken = first.Refresh });
            using var current = host.Client(rotated.Body.GetProperty("accessToken").GetString());
            using var other = host.Client(second.Body.GetProperty("accessToken").GetString());
            Assert.Equal(HttpStatusCode.OK, (await current.GetAsync("private")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await http.PostAsJsonAsync("api/admin/auth/refresh", new { refreshToken = first.Refresh })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await current.GetAsync("private")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await http.PostAsJsonAsync("api/admin/auth/refresh", new { refreshToken = rotated.Refresh })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("private")).StatusCode);
            (await http.PostAsJsonAsync("api/admin/auth/logout", new { refreshToken = second.Refresh })).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("private")).StatusCode);
        }
        finally
        {
            await c.ExecuteAsync(
                "DELETE dbo.System_Admin_RefreshTokens WHERE AdminUserId=@id;DELETE dbo.System_Admin_Users WHERE Id=@id",
                new { id });
        }
    }

    [Fact]
    public async Task Recovery_HTTP_uses_real_SQL_and_captured_mail_and_does_not_disclose_missing_user()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        await using var host = await Host.Create(sql);
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = d.MemberAUserId });
        using var http = host.Client();
        try
        {
            var known = await http.PostAsJsonAsync("api/ForgotPassword/send-code", new { email });
            known.EnsureSuccessStatusCode();
            var missing = await http.PostAsJsonAsync(
                "api/ForgotPassword/send-code",
                new { email = "missing-" + Guid.NewGuid().ToString("N")[..12] + "@example.invalid" });
            missing.EnsureSuccessStatusCode();
            Assert.Equal(await known.Content.ReadAsStringAsync(), await missing.Content.ReadAsStringAsync());
            Assert.Matches("^[0-9]{6}$", host.Code!);
            Assert.Equal(
                "",
                await c.ExecuteScalarAsync<string>(
                    "SELECT Code FROM dbo.Password_Reset_Tokens WHERE User_ID=@id AND Is_Code_Used=0",
                    new { id = d.MemberAUserId }));
            var verify = await http.PostAsJsonAsync("api/ForgotPassword/verify-code", new { email, code = host.Code });
            verify.EnsureSuccessStatusCode();
            var token = (await verify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("resetToken").GetString();
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await http.PostAsJsonAsync("api/ForgotPassword/verify-code", new { email, code = host.Code })).StatusCode);
            var body = new
            {
                email,
                resetToken = token,
                newPassword = "Synthetic-reset-password-1!",
                confirmPassword = "Synthetic-reset-password-1!"
            };
            (await http.PostAsJsonAsync("api/ForgotPassword/reset-password", body)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("api/ForgotPassword/reset-password", body)).StatusCode);
            Assert.Null(await c.ExecuteScalarAsync<string>(
                "SELECT Reset_Token FROM dbo.Password_Reset_Tokens WHERE User_ID=@id",
                new { id = d.MemberAUserId }));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Password_Reset_Tokens WHERE User_ID=@id", new { id = d.MemberAUserId });
        }
    }

    private sealed class Feature : ControllerFeatureProvider
    {
        protected override bool IsController(TypeInfo type)
            => type.AsType() == typeof(AdminAuthController) || type.AsType() == typeof(ForgotPasswordController);
    }

    private sealed class Host : IAsyncDisposable
    {
        private WebApplication app = null!;
        public string? Code;

        public static async Task<Host> Create(SqlServerIntegrationFixture sql)
        {
            var host = new Host();
            var b = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Testing",
                Args = [],
                ContentRootPath = AppContext.BaseDirectory
            });
            b.Configuration.Sources.Clear();
            b.Configuration.AddConfiguration(AccountRecoverySqlTests.Config(sql.Configuration));
            b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:Issuer"] = "taskrite-tests",
                ["Jwt:Audience"] = "taskrite-tests"
            });
            b.Logging.ClearProviders();
            b.WebHost.UseUrls("http://127.0.0.1:0");
            b.Services.AddTaskRiteAuthentication(b.Configuration);
            b.Services.AddScoped<IAuthSessionValidator, AuthSessionValidator>();
            b.Services.AddSingleton<IAuthTokenService, JwtTokenService>();
            b.Services.AddOptions<DistributedRateLimitOptions>();
            b.Services.AddSingleton<IRateLimitClock, SystemRateLimitClock>();
            b.Services.AddScoped<IRateLimitCounterStore, SqlRateLimitCounterStore>();
            b.Services.AddScoped<IDistributedRateLimiter, DistributedRateLimiter>();
            b.Services.AddScoped<ISystemAdminAuthRepository, SystemAdminAuthRepository>();
            b.Services.AddScoped<ISystemAdminAuthService, SystemAdminAuthService>();
            b.Services.AddSingleton(InterfaceStub.Make<IAdminMfaService>((_, _) =>
                throw new InvalidOperationException("Synthetic admin has no MFA.")));
            b.Services.AddScoped<IForgotPasswordRepository, ForgotPasswordRepository>();
            b.Services.AddScoped<IForgotPasswordService, ForgotPasswordService>();
            b.Services.AddSingleton(InterfaceStub.Make<IEmailProviderPolicy>((method, _) => method == "get_RequiresSmtpSettings"
                ? false
                : SystemEmailProvider.Smtp));
            b.Services.AddSingleton(InterfaceStub.Make<IForgotPasswordEmailSender>((method, args) =>
            {
                Assert.Equal("SendResetCodeAsync", method);
                host.Code = (string)args![3]!;
                return Task.CompletedTask;
            }));
            b.Services.AddControllers().AddApplicationPart(typeof(AdminAuthController).Assembly).ConfigureApplicationPartManager(m =>
            {
                m.FeatureProviders.Clear();
                m.FeatureProviders.Add(new Feature());
            });
            host.app = b.Build();
            host.app.UseAuthentication();
            host.app.UseAuthorization();
            host.app.MapControllers();
            host.app
                .MapGet("/private", () => "authenticated")
                .RequireAuthorization(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            await host.app.StartAsync();
            return host;
        }

        public HttpClient Client(string? jwt = null)
        {
            var c = new HttpClient(new HttpClientHandler { UseCookies = false })
            {
                BaseAddress = new Uri(
                    app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            if (jwt != null)
                c.DefaultRequestHeaders.Authorization = new("Bearer", jwt);
            return c;
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
