using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class LoginRecoveryHttpTests : IClassFixture<SqlServerIntegrationFixture>
{
    private const string Password = "Synthetic#Password91";

    private static IConfiguration Configuration(LegacyLab lab)
    {
        using var scope = lab.Scope();
        return scope.ServiceProvider.GetRequiredService<IConfiguration>();
    }

    private static void LoginKey(IConfiguration c)
    {
        c["Auth:LoginOtp:ActiveKeyId"] = "synthetic";
        c["Auth:LoginOtp:Keys:synthetic"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
            "Independent synthetic login OTP key; never production")));
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"Expected success, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Refresh(HttpResponseMessage r)
    {
        const string p = "taskrite_refresh_token=";
        var h = Assert.Single(r.Headers
            .GetValues("Set-Cookie")
            .Where(x => x.StartsWith(p, StringComparison.Ordinal) && x.Split(';', 2)[0].Length > p.Length));
        Assert.Contains("httponly", h, StringComparison.OrdinalIgnoreCase);
        return Uri.UnescapeDataString(h.Split(';', 2)[0][p.Length..]);
    }

    private static async Task<int> Register(LegacyLab lab, HttpClient http)
    {
        var data = await Ok(await http.PostAsJsonAsync(
            "api/auth/register",
            new
            {
                Username = "recovery_user",
                Email = "recovery@example.invalid",
                Password,
                Name = "Synthetic",
                Surname = "Recovery",
                AccountName = "Synthetic company",
                WorkspaceName = ""
            }));
        var uri = new Uri(lab.Mail.Verification["recovery@example.invalid"]);
        var token = HttpUtility.ParseQueryString(uri.Query)["token"]!;
        await Ok(await http.GetAsync("api/auth/verify-email?token=" + Uri.EscapeDataString(token)));
        return data.GetProperty("userId").GetInt32();
    }

    private static async Task<(string Access, string Refresh)> Login(
        LegacyLab lab,
        HttpClient http,
        string password = Password,
        bool negativeOtp = false)
    {
        var login = await Ok(await http.PostAsJsonAsync("api/auth/login", new { Username = "recovery_user", Password = password }));
        var temp = login.GetProperty("tempToken").GetString();
        var code = lab.Mail.Otp["recovery@example.invalid"];
        if (negativeOtp)
        {
            var wrong = code == "000000" ? "000001" : "000000";
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await http.PostAsJsonAsync("api/auth/verify-login-otp", new { TempToken = temp, Code = wrong })).StatusCode);
        }
        var response = await http.PostAsJsonAsync("api/auth/verify-login-otp", new { TempToken = temp, Code = code });
        var auth = await Ok(response);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await http.PostAsJsonAsync("api/auth/verify-login-otp", new { TempToken = temp, Code = code })).StatusCode);
        Assert.False(auth.TryGetProperty("refreshToken", out var raw) && raw.ValueKind == JsonValueKind.String);
        return (auth.GetProperty("accessToken").GetString()!, Refresh(response));
    }

    [Fact]
    public async Task Missing_key_and_missing_schema_are_distinct_fail_closed_causes()
    {
        await using var lab = await LegacyLab.CreateAsync();
        var config = Configuration(lab);
        config["Auth:LoginOtp:ActiveKeyId"] = null;
        config["Auth:LoginOtp:Keys:synthetic"] = null;
        var key = await Assert.ThrowsAsync<InvalidOperationException>(() => new AuthRepository(config).CreateLoginOtpAsync(
            1,
            "123456",
            "synthetic",
            TurkeyTime.Now.AddMinutes(5)));
        Assert.Contains("configuration", key.Message, StringComparison.OrdinalIgnoreCase);
        LoginKey(config);
        _ = new LoginOtpProtection(config);
        await using (var change = new SqlConnection(lab.Connection))
            await change.ExecuteAsync("ALTER TABLE dbo.Login_OTP_Tokens DROP CONSTRAINT CK_LoginOtp_NoPlaintext");
        var schema = await Assert.ThrowsAsync<InvalidOperationException>(() => new AuthRepository(config).CreateLoginOtpAsync(
            1,
            "123456",
            "synthetic",
            TurkeyTime.Now.AddMinutes(5)));
        Assert.Contains("storage schema is not ready", schema.Message);
        await using var c = new SqlConnection(lab.Connection);
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens"));
    }

    [Theory]
    [InlineData("SaaS")]
    [InlineData("Enterprise")]
    public async Task Normal_login_OTP_refresh_and_recovery_preserve_single_use_and_session_revocation(string mode)
    {
        await using var lab = await LegacyLab.CreateAsync(triggerEnabled: true);
        using var http = lab.Http();
        var id = await Register(lab, http);
        var config = Configuration(lab);
        config["Deployment:Mode"] = mode;
        var recovery = AccountRecoverySqlTests.Config(config);
        foreach (var item in recovery.GetSection("Auth:RecoverySecrets").AsEnumerable())
            if (item.Value != null)
                config[item.Key] = item.Value;
        await using var c = new SqlConnection(lab.Connection);
        await c.OpenAsync();
        await CurrentRuntimeFixture.ExecuteAsync(c, "/work/database/migrations/0056_recovery_secret_fingerprints.sql");
        var first = await Login(lab, http, negativeOtp: true);
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE Code IS NOT NULL"));
        var rotatedResponse = await http.PostAsJsonAsync("api/auth/refresh", new { RefreshToken = first.Refresh });
        await Ok(rotatedResponse);
        var rotated = Refresh(rotatedResponse);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await http.PostAsJsonAsync("api/auth/refresh", new { RefreshToken = first.Refresh })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await http.PostAsJsonAsync("api/auth/refresh", new { RefreshToken = rotated })).StatusCode);
        var current = await Login(lab, http);
        http.DefaultRequestHeaders.Authorization = new("Bearer", current.Access);
        await Ok(await http.PostAsJsonAsync("api/auth/verify-password", new { Password }));
        await Ok(await http.PostAsJsonAsync("api/ForgotPassword/send-code", new { Email = "recovery@example.invalid" }));
        var code = lab.Mail.Reset["recovery@example.invalid"];
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.Password_Reset_Tokens
            WHERE User_ID=@id AND (Code<>'' OR Reset_Token IS NOT NULL)
            """, new { id }));
        var verified = await Ok(await http.PostAsJsonAsync(
            "api/ForgotPassword/verify-code",
            new { Email = "recovery@example.invalid", Code = code }));
        var reset = verified.GetProperty("resetToken").GetString();
        const string replacement = "Synthetic#Replacement21";
        var body = new { Email = "recovery@example.invalid", ResetToken = reset, NewPassword = replacement, ConfirmPassword = replacement };
        await Ok(await http.PostAsJsonAsync("api/ForgotPassword/reset-password", body));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("api/ForgotPassword/reset-password", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("api/auth/verify-password", new { Password })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await http.PostAsJsonAsync("api/auth/refresh", new { RefreshToken = current.Refresh })).StatusCode);
        http.DefaultRequestHeaders.Authorization = null;
        var after = await Login(lab, http, replacement);
        http.DefaultRequestHeaders.Authorization = new("Bearer", after.Access);
        await Ok(await http.PostAsJsonAsync("api/auth/verify-password", new { Password = replacement }));
    }

    [Fact]
    public async Task Real_HTTP_normal_login_and_recovery_budgets_apply_before_credential_work()
    {
        await using var lab = await LegacyLab.CreateAsync(triggerEnabled: true);
        using var http = lab.Http();
        await Register(lab, http);
        for (var i = 0; i < 5; i++)
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await http.PostAsJsonAsync(
                    "api/auth/login",
                    new { Username = "recovery_user", Password = "synthetic-wrong" })).StatusCode);
        var limited = await http.PostAsJsonAsync("api/auth/login", new { Username = "recovery_user", Password });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        for (var i = 0; i < 30; i++)
            await Ok(await http.PostAsJsonAsync("api/ForgotPassword/send-code", new { Email = $"unknown-{i}@example.invalid" }));
        var recovery = await http.PostAsJsonAsync("api/ForgotPassword/send-code", new { Email = "unknown-31@example.invalid" });
        Assert.Equal(HttpStatusCode.TooManyRequests, recovery.StatusCode);
        Assert.NotNull(recovery.Headers.RetryAfter);
    }
}
