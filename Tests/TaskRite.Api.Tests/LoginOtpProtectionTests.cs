using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class LoginOtpProtectionTests
{
    private static Dictionary<string, string?> Settings() => new()
    {
        ["Auth:LoginOtp:ActiveKeyId"] = "ephemeral-a",
        ["Auth:LoginOtp:Keys:ephemeral-a"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
    };

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Correct_code_is_accepted_and_wrong_code_user_token_purpose_and_key_are_rejected()
    {
        var values = Settings();
        var p = new LoginOtpProtection(Config(values));
        var code = LoginOtpProtection.GenerateCode();
        var stored = p.Create(7, "challenge-a", code);
        Assert.True(p.Verify(p.ActiveKeyId, "login", 7, "challenge-a", code, stored));
        var wrong = code[0] == '0' ? "1" + code[1..] : "0" + code[1..];
        Assert.False(p.Verify(p.ActiveKeyId, "login", 7, "challenge-a", wrong, stored));
        Assert.False(p.Verify(p.ActiveKeyId, "login", 8, "challenge-a", code, stored));
        Assert.False(p.Verify(p.ActiveKeyId, "login", 7, "challenge-b", code, stored));
        Assert.False(p.Verify(p.ActiveKeyId, "password-reset", 7, "challenge-a", code, stored));
        Assert.False(p.Verify("unknown", "login", 7, "challenge-a", code, stored));
        Assert.False(p.Create(7, "challenge-b", code).SequenceEqual(stored));
        var differentKey = new LoginOtpProtection(Config(Settings()));
        Assert.False(differentKey.Verify(p.ActiveKeyId, "login", 7, "challenge-a", code, stored));
    }

    [Fact]
    public void Generation_is_six_ascii_digits_and_leading_zero_round_trips()
    {
        for (var i = 0; i < 128; i++)
            Assert.True(LoginOtpProtection.IsCode(LoginOtpProtection.GenerateCode()));
        var p = new LoginOtpProtection(Config(Settings()));
        var stored = p.Create(7, "challenge", "000007");
        Assert.True(p.Verify(p.ActiveKeyId, "login", 7, "challenge", "000007", stored));
        Assert.False(p.Verify(p.ActiveKeyId, "login", 7, "challenge", "7", stored));
    }

    [Fact]
    public void Authentication_security_version_is_bound_to_the_verifier()
    {
        var p = new LoginOtpProtection(Config(Settings()));
        var code = LoginOtpProtection.GenerateCode();
        var stored = p.Create(7, "challenge", code, 4);
        Assert.True(p.Verify(p.ActiveKeyId, "login", 7, "challenge", code, stored, 4));
        Assert.False(p.Verify(p.ActiveKeyId, "login", 7, "challenge", code, stored, 5));
        Assert.False(p.Create(7, "challenge", code, 5).SequenceEqual(stored));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("１２３４５６")]
    [InlineData(" 12345")]
    [InlineData("abcdef")]
    public void Malformed_codes_are_rejected(string input) => Assert.False(LoginOtpProtection.IsCode(input));

    [Theory]
    [InlineData("missing")]
    [InlineData("short")]
    [InlineData("base64")]
    [InlineData("id")]
    [InlineData("ttl-zero")]
    [InlineData("ttl-long")]
    [InlineData("attempts-zero")]
    [InlineData("attempts-long")]
    [InlineData("placeholder")]
    public void Invalid_secret_and_policy_fail_closed_without_echoing_material(string variant)
    {
        var d = Settings();
        switch (variant)
        {
            case "missing":
                d.Remove("Auth:LoginOtp:Keys:ephemeral-a");
                break;
            case "short":
                d["Auth:LoginOtp:Keys:ephemeral-a"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
                break;
            case "base64":
                d["Auth:LoginOtp:Keys:ephemeral-a"] = "invalid-secret-material";
                break;
            case "id":
                d["Auth:LoginOtp:ActiveKeyId"] = "bad:id";
                break;
            case "ttl-zero":
                d["Auth:LoginOtp:TtlMinutes"] = "0";
                break;
            case "ttl-long":
                d["Auth:LoginOtp:TtlMinutes"] = "11";
                break;
            case "attempts-zero":
                d["Auth:LoginOtp:MaxAttempts"] = "0";
                break;
            case "attempts-long":
                d["Auth:LoginOtp:MaxAttempts"] = "11";
                break;
            case "placeholder":
                d["Auth:LoginOtp:Keys:ephemeral-a"] = Convert.ToBase64String(new byte[32]);
                break;
        }
        var exception = Assert.Throws<InvalidOperationException>(() => new LoginOtpProtection(Config(d)));
        Assert.False(exception.ToString().Contains(d.GetValueOrDefault("Auth:LoginOtp:Keys:ephemeral-a") ?? "absent", StringComparison.Ordinal));
    }

    [Fact]
    public void Rotation_accepts_retained_keys_writes_active_key_and_rejects_removed_keys()
    {
        var d = Settings();
        var old = new LoginOtpProtection(Config(d));
        var code = LoginOtpProtection.GenerateCode();
        var verifier = old.Create(7, "challenge", code);
        d["Auth:LoginOtp:ActiveKeyId"] = "ephemeral-b";
        d["Auth:LoginOtp:Keys:ephemeral-b"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var rotated = new LoginOtpProtection(Config(d));
        Assert.True(rotated.Verify(old.ActiveKeyId, "login", 7, "challenge", code, verifier));
        Assert.False(rotated.Create(7, "challenge", code).SequenceEqual(verifier));
        d.Remove("Auth:LoginOtp:Keys:ephemeral-a");
        Assert.False(new LoginOtpProtection(Config(d)).Verify(old.ActiveKeyId, "login", 7, "challenge", code, verifier));
    }

    [Fact]
    public void Null_legacy_plaintext_and_corrupt_verifiers_are_never_a_fallback()
    {
        var p = new LoginOtpProtection(Config(Settings()));
        Assert.False(p.Verify(null, "login", 7, "challenge", "000007", null));
        Assert.False(p.Verify(p.ActiveKeyId, "login", 7, "challenge", "000007", Encoding.ASCII.GetBytes("000007")));
        Assert.False(p.Verify(p.ActiveKeyId, "login", 7, "challenge", "000007", new byte[31]));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("test-only")]
    [InlineData("memory-source")]
    public void Production_startup_rejects_missing_or_explicitly_test_only_otp_keys(string variant)
    {
        var d = Settings();
        d["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        d["ConnectionStrings:Default"] = "Server=unused.invalid;Database=Unused;";
        d["ConnectionStrings:Dashboard"] = "Server=unused.invalid;Database=Unused;";
        d["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        d["AdminAuth:RequireMfa"] = "true";
        d["AdminAuth:MfaSecretProtection:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        if (variant == "missing")
            d.Remove("Auth:LoginOtp:Keys:ephemeral-a");
        else if (variant == "test-only")
            d["Auth:LoginOtp:TestOnlyKeys"] = "true";
        var env = RemediationProxy.Stub<IWebHostEnvironment>((method, _) => method == "get_EnvironmentName"
            ? "Production"
            : throw new InvalidOperationException("Unexpected environment I/O."));
        var error = Assert.Throws<InvalidOperationException>(() => ConfigurationGuard.Validate(Config(d), env));
        Assert.Contains("OTP", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Deployment_key_source_accepts_environment_override_without_persisting_test_material()
    {
        var prefix = "TASKRITE_OTP_UNIT_" + Guid.NewGuid().ToString("N") + "_";
        var variable = prefix + "Auth__LoginOtp__Keys__ephemeral-a";
        try
        {
            Environment.SetEnvironmentVariable(variable, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            var config = new ConfigurationBuilder().AddInMemoryCollection(Settings()).AddEnvironmentVariables(prefix).Build();
            LoginOtpProtection.RequireDeploymentKeySources(config);
            _ = new LoginOtpProtection(config);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void SQL_source_contains_no_plaintext_parameter_or_comparison_and_has_transaction_fences()
    {
        var root = Root();
        var source = File.ReadAllText(Path.Combine(root, "src/TaskRite.Api.Infrastructure/Auth/AuthRepository.LoginOtp.cs"));
        var create = source[source.IndexOf(
            "public async Task CreateLoginOtpAsync",
            StringComparison.Ordinal)..source.IndexOf("public async Task<int?> ClaimLoginOtpAsync", StringComparison.Ordinal)];
        var claim = source[source.IndexOf(
            "public async Task<int?> ClaimLoginOtpAsync",
            StringComparison.Ordinal)..source.IndexOf("public async Task<AuthOtpUserRecord?>", StringComparison.Ordinal)];
        Assert.DoesNotContain("@code", create, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@code", claim, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NULL,@tempToken", create);
        Assert.Contains("CodeVerifier", create);
        Assert.Contains("BeginTransactionAsync", claim);
        Assert.Contains("Hint(\"UPDLOCK,HOLDLOCK\")", claim);
        Assert.Contains("ForUpdate()", claim);
        Assert.Contains("FailedAttempts<MaxAttempts", claim);
        Assert.Contains("Expires_At>", claim);
        Assert.Contains("matches && affected == 1", claim);
        Assert.Contains("LoginOtpStorageSchema.RequireAsync", create);
        var migration = File.ReadAllText(Path.Combine(root, "database/migrations/0081_login_otp_verifier.sql"));
        Assert.Contains("SET Is_Used = 1, Code = NULL", migration);
        Assert.Contains("CK_LoginOtp_NoPlaintext CHECK(Code IS NULL)", migration);
        Assert.Contains("UX_LoginOtp_OneActiveUser", migration);
    }

    [Fact]
    public void Public_login_contract_has_no_code_or_verifier_in_issued_response()
    {
        var names = JsonSerializer.Serialize(new VerifyEmailResponseDto { TempToken = "public-challenge", Message = "sent" });
        Assert.DoesNotContain("verifier", names, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("code", names, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Session_storage_failure_after_consumption_never_replays_or_returns_credentials()
    {
        var consumed = 0;
        var sessionAttempts = 0;
        var repository = RemediationProxy.Stub<IAuthRepository>((method, _) => method switch
        {
            "ClaimLoginOtpAsync" => Task.FromResult<int?>(Interlocked.CompareExchange(ref consumed, 1, 0) == 0 ? 7 : null),
            "GetOtpUserAsync" => Task.FromResult<AuthOtpUserRecord?>(new() { UserId = 7, Username = "fixture" }),
            "CreateRefreshTokenAsync" => FailSession(),
            _ => throw new InvalidOperationException("Unexpected auth I/O.")
        });
        Task<Guid> FailSession()
        {
            sessionAttempts++;
            return Task.FromException<Guid>(new IOException("Synthetic session store failure."));
        }
        var limiter = RemediationProxy.Stub<IDistributedRateLimiter>((method, args) => Task.FromResult(RateLimitDecision.Allowed((string)args[0]!, "fixture")));
        var tokens = RemediationProxy.Stub<IAuthTokenService>((method, _) => method == "GenerateRefreshToken"
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            : throw new InvalidOperationException("Access token must not be minted."));
        var service = new AuthService(repository, RemediationProxy.Stub<IAuthEmailSender>((_, _) => throw new InvalidOperationException("No mail allowed.")), limiter, tokens,
            RemediationProxy.Stub<IEntitlementService>((_, _) => throw new InvalidOperationException("No entitlement I/O.")), new ConfigurationBuilder().Build());
        var input = new VerifyLoginOtpRequest { TempToken = "fixture", Code = "000007" };
        await Assert.ThrowsAsync<IOException>(() => service.VerifyLoginOtpAsync(input, "192.0.2.1"));
        Assert.False((await service.VerifyLoginOtpAsync(input, "192.0.2.1")).Succeeded);
        Assert.Equal(1, sessionAttempts);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TaskRite.Api.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root unavailable.");
    }
}
