using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;
using Xunit.Abstractions;

namespace TaskRite.Api.Tests;

// Pure production-service tests with strict dependency fakes. No host, SQL, SMTP or HTTP client.
public sealed class FreeSaasPasswordRegressionTests(ITestOutputHelper output)
{
    private const string Password = "SyntheticOnly-Strong123!";

    [Fact]
    public void New_hash_has_current_cost_random_salt_and_validates_without_rehash()
    {
        var timer = Stopwatch.StartNew();
        var hash = PasswordHasher.HashPassword(Password);
        var hashMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        Assert.True(PasswordHasher.VerifyPassword(Password, hash, out var rehash));
        var verifyMs = timer.Elapsed.TotalMilliseconds;
        Assert.False(rehash);
        Assert.StartsWith("PBKDF2-SHA256$600000$", hash);
        var parts = hash.Split('$');
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length);
        Assert.NotEqual(hash, PasswordHasher.HashPassword(Password));
        Assert.False(PasswordHasher.VerifyPassword("wrong", hash, out rehash));
        Assert.False(rehash);
        output.WriteLine($"Local only: hashMs={hashMs:F2}, verifyMs={verifyMs:F2}; not production capacity evidence.");
    }

    [Theory]
    [InlineData(100_000, true)]
    [InlineData(600_000, false)]
    [InlineData(650_000, false)]
    public void Existing_pbkdf2_format_remains_compatible(int iterations, bool needsRehash)
    {
        var salt = Enumerable.Range(0, 16).Select(x => (byte)x).ToArray();
        var bytes = Rfc2898DeriveBytes.Pbkdf2(Password, salt, iterations, HashAlgorithmName.SHA256, 32);
        var hash = $"PBKDF2-SHA256${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(bytes)}";
        Assert.True(PasswordHasher.VerifyPassword(Password, hash, out var rehash));
        Assert.Equal(needsRehash, rehash);
        Assert.False(PasswordHasher.VerifyPassword("wrong", hash, out rehash));
        Assert.False(rehash);
    }

    [Fact]
    public void Legacy_sha256_accepts_both_hex_cases_and_rehashes_only_success()
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Password)));
        foreach (var candidate in new[] { hash, hash.ToLowerInvariant() })
        {
            Assert.True(PasswordHasher.VerifyPassword(Password, candidate, out var rehash));
            Assert.True(rehash);
            Assert.False(PasswordHasher.VerifyPassword("wrong", candidate, out rehash));
            Assert.False(rehash);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("2147483647")]
    [InlineData("2000001")]
    [InlineData("99999999999999")]
    [InlineData(" 600000")]
    public void Invalid_or_excessive_work_factor_is_rejected_before_KDF(string iterations)
    {
        var hash = $"PBKDF2-SHA256${iterations}${Convert.ToBase64String(new byte[16])}${Convert.ToBase64String(new byte[32])}";
        Assert.False(PasswordHasher.VerifyPassword(Password, hash, out var rehash));
        Assert.False(rehash);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("broken", "broken")]
    [InlineData("AA==", "AA==")]
    public void Invalid_salt_and_key_cannot_form_a_valid_hash(string salt, string key)
    {
        Assert.False(PasswordHasher.VerifyPassword(Password, $"PBKDF2-SHA256$600000${salt}${key}", out var rehash));
        Assert.False(rehash);
    }
}

public sealed class FreeSaasOutboxConfigurationTests
{
    public static IEnumerable<object[]> Combinations() =>
        from producer in new[] { false, true }
        from dispatcher in new[] { false, true }
        from cas in new[] { false, true }
        from chat in new[] { false, true }
        select new object[] { producer, dispatcher, cas, chat };

    [Theory]
    [MemberData(nameof(Combinations))]
    public void Producer_dispatcher_and_adopted_writers_must_match(bool producer, bool dispatcher, bool cas, bool chat)
    {
        var valid = !producer && !dispatcher || producer && dispatcher && cas && chat;
        void Validate() => NotificationOutboxContract.RequireCompatibleCapabilities(producer.ToString(), dispatcher.ToString(), cas.ToString(), chat.ToString());
        if (valid)
            Validate();
        else
            Assert.Throws<NotificationOutboxUnavailableException>(Validate);
    }

    [Fact]
    public void Default_disabled_mode_does_not_require_CAS_or_chat_activation()
        => NotificationOutboxContract.RequireCompatibleCapabilities(null, null, null, null);

    [Theory]
    [InlineData("1", "false")]
    [InlineData("true", "yes")]
    public void Malformed_flags_fail_closed(string producer, string dispatcher)
        => Assert.Throws<NotificationOutboxUnavailableException>(() => NotificationOutboxContract.RequireCompatibleCapabilities(producer, dispatcher, "true", "true"));

    [Fact]
    public void Startup_guard_rejects_mismatch_before_development_or_database_access()
    {
        var env = InterfaceStub.Make<IWebHostEnvironment>((_, _) => throw new Exception("Environment must not be read before rejecting capabilities."));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [NotificationOutboxContract.ProducerFlag] = "true",
            [NotificationOutboxContract.DispatcherFlag] = "false"
        }).Build();
        Assert.Throws<NotificationOutboxUnavailableException>(() => ConfigurationGuard.Validate(config, env));
    }
}

public sealed class FreeSaasOtpRegressionTests
{
    [Theory]
    [InlineData("missing")]
    [InlineData("dispatch")]
    [InlineData("timeout")]
    public async Task Mail_failure_does_not_return_a_challenge_or_session(string failure)
    {
        var f = new OtpFixture { Failure = failure };
        var result = await f.Service().LoginAsync(new() { Username = "fixture", Password = OtpFixture.Password }, "192.0.2.1");
        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.ServiceUnavailable, result.ErrorType);
        Assert.Null(result.Value);
        Assert.DoesNotContain("synthetic-secret", result.Message!);
        Assert.Equal(failure == "missing" ? 0 : 1, f.Mints);
        Assert.Equal(failure == "missing" ? 0 : 1, f.Sends);
    }

    [Fact]
    public async Task Request_cancellation_is_propagated_and_not_retried()
    {
        using var cancel = new CancellationTokenSource();
        var f = new OtpFixture { Cancel = cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service().LoginAsync(
            new() { Username = "fixture", Password = OtpFixture.Password },
            "192.0.2.1",
            cancel.Token));
        Assert.Equal(1, f.Mints);
        Assert.Equal(1, f.Sends);
    }

    [Fact]
    public async Task Dispatch_acceptance_is_not_reported_as_recipient_delivery_or_authentication()
    {
        var f = new OtpFixture();
        var result = await f.Service().LoginAsync(new() { Username = "fixture", Password = OtpFixture.Password }, "192.0.2.1");
        Assert.True(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Value!.TempToken));
        Assert.Equal(1, f.Mints);
        Assert.Equal(1, f.Sends);
        Assert.DoesNotContain("was sent", result.Value.Message);
    }

    [Fact]
    public async Task Delivery_budget_denial_preserves_existing_challenge_and_sends_nothing()
    {
        var f = new OtpFixture { DenyDelivery = true };
        var result = await f.Service().LoginAsync(new() { Username = "fixture", Password = OtpFixture.Password }, "192.0.2.1");
        Assert.Equal(OperationErrorType.TooManyRequests, result.ErrorType);
        Assert.Equal(0, f.Mints);
        Assert.Equal(0, f.Sends);
    }

    [Fact]
    public async Task Controller_preserves_message_error_shape_with_503_for_mail_unavailability()
    {
        var auth = InterfaceStub.Make<IAuthService>((_, _) => Task.FromResult(OperationResult<VerifyEmailResponseDto>.ServiceUnavailable("Try later")));
        var controller = new AuthController(
            auth,
            InterfaceStub.Deny<IDistributedRateLimiter>(),
            InterfaceStub.Deny<IWebHostEnvironment>(),
            new ConfigurationBuilder().Build(),
            new TaskRiteMetrics(),
            NullLogger<AuthController>.Instance);
        controller.ControllerContext = new() { HttpContext = new DefaultHttpContext() };
        var result = Assert.IsType<ObjectResult>(await controller.Login(new(), default));
        Assert.Equal(503, result.StatusCode);
        Assert.Equal("Try later", result.Value!.GetType().GetProperty("message")!.GetValue(result.Value));
    }

    [Fact]
    public async Task Successful_login_upgrades_legacy_hash_before_issuing_a_challenge()
    {
        var f = new OtpFixture { UseLegacyHash = true };
        var result = await f.Service().LoginAsync(new() { Username = "fixture", Password = OtpFixture.Password }, "192.0.2.1");
        Assert.True(result.Succeeded);
        Assert.NotNull(f.Rehashed);
        Assert.StartsWith("PBKDF2-SHA256$600000$", f.Rehashed);
        Assert.True(PasswordHasher.VerifyPassword(OtpFixture.Password, f.Rehashed!, out var rehash));
        Assert.False(rehash);
        Assert.Equal(1, f.Mints);
        Assert.Equal(1, f.Sends);
    }

    [Fact]
    public async Task Legacy_hash_upgrade_is_bound_to_the_verified_hash_and_a_concurrent_reset_stops_sign_in()
    {
        var f = new OtpFixture { UseLegacyHash = true, ConcurrentReset = true };
        var result = await f.Service().LoginAsync(new() { Username = "fixture", Password = OtpFixture.Password }, "192.0.2.1");
        Assert.Equal(OperationErrorType.Unauthorized, result.ErrorType);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OtpFixture.Password))), f.ExpectedHash);
        Assert.Null(f.Rehashed);
        Assert.Equal(0, f.Mints);
        Assert.Equal(0, f.Sends);
    }

    [Fact]
    public async Task Wrong_password_never_upgrades_legacy_hash_or_sends_mail()
    {
        var f = new OtpFixture { UseLegacyHash = true };
        var result = await f.Service().LoginAsync(new() { Username = "fixture", Password = "wrong" }, "192.0.2.1");
        Assert.Equal(OperationErrorType.Unauthorized, result.ErrorType);
        Assert.Null(f.Rehashed);
        Assert.Equal(0, f.Mints);
        Assert.Equal(0, f.Sends);
    }

    private sealed class OtpFixture
    {
        public const string Password = "SyntheticOnly123!";
        private static readonly string Hash = PasswordHasher.HashPassword(Password);
        public string Failure = "";
        public int Mints, Sends;
        public bool DenyDelivery, UseLegacyHash, ConcurrentReset;
        public string? Rehashed, ExpectedHash;
        public CancellationTokenSource? Cancel;

        public AuthService Service()
        {
            var repo = InterfaceStub.Make<IAuthRepository>((name, args) => name switch
            {
                "GetUserForLoginAsync" => Task.FromResult<AuthUserRecord?>(new()
                {
                    UserId = 1,
                    Username = "fixture",
                    PasswordHash = UseLegacyHash ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Password))) : Hash,
                    Email = "fixture@fixture.invalid",
                    IsActive = true,
                    IsEmailVerified = true
                }),
                "GetActiveSmtpSettingsAsync" => Task.FromResult<AuthSmtpSettings?>(Failure == "missing" ? null : new()),
                "CreateLoginOtpAsync" => Mint(),
                "UpdatePasswordHashAsync" => Rehash((string)args![1]!, (string)args![2]!),
                _ => throw new Exception("Unexpected repository/session call: " + name)
            });
            Task Mint()
            {
                Mints++;
                return Task.CompletedTask;
            }
            Task<bool> Rehash(string expected, string hash)
            {
                ExpectedHash = expected;
                if (ConcurrentReset)
                    return Task.FromResult(false);
                Rehashed = hash;
                return Task.FromResult(true);
            }
            var sender = InterfaceStub.Make<IAuthEmailSender>((name, _) =>
            {
                Assert.Equal("SendLoginOtpAsync", name);
                Sends++;
                if (Cancel is not null)
                {
                    Cancel.Cancel();
                    return Task.FromCanceled(Cancel.Token);
                }
                return Failure == "dispatch" ? Task.FromException(new IOException("synthetic-secret")) :
                    Failure == "timeout" ? Task.FromException(new OperationCanceledException("synthetic-secret")) : Task.CompletedTask;
            });
            var limiter = InterfaceStub.Make<IDistributedRateLimiter>((name, args) =>
            {
                // The delivery budget is checked before SMTP is read and spent right before a code is minted.
                Assert.Contains(name, new[] { "CheckAsync", "ConsumeAsync" });
                var policy = (string)args![0]!;
                return Task.FromResult(
                    DenyDelivery && policy == RateLimitPolicyNames.AuthLoginOtpSend
                        ? RateLimitDecision.Denied(policy, "fixture", 60)
                        : RateLimitDecision.Allowed(policy, "fixture"));
            });
            return new(repo, sender, limiter, InterfaceStub.Deny<IAuthTokenService>(), InterfaceStub.Deny<IEntitlementService>(), new ConfigurationBuilder().Build());
        }
    }
}

public sealed class FreeSaasTenantBoundaryRegressionTests
{
    [Theory]
    [InlineData("list")]
    [InlineData("download")]
    [InlineData("stream")]
    [InlineData("delete")]
    [InlineData("upload")]
    public async Task Foreign_product_file_operations_stop_before_storage_or_side_effects(string operation)
    {
        var checkedScopes = new List<int>();
        var repository = InterfaceStub.Make<ICdnRepository>((name, args) => name switch
        {
            "GetFileForDownloadAsync" => Task.FromResult<CdnStoredFile?>(new()
            {
                Id = 99,
                ProductId = 20,
                Module = "general",
                OriginalName = "foreign.txt",
                MimeType = "text/plain",
                FilePath = "never-read"
            }),
            "HasProductAccessAsync" => Denied((int)args![0]!),
            _ => throw new Exception("Unauthorized downstream repository call: " + name)
        });
        Task<bool> Denied(int product)
        {
            checkedScopes.Add(product);
            return Task.FromResult(false);
        }
        var service = new CdnService(
            InterfaceStub.Deny<IBillingService>(),
            repository,
            InterfaceStub.Deny<ICdnStorage>(),
            InterfaceStub.Deny<ICdnRealtimeNotifier>(),
            new CdnEntityAuthorizer(InterfaceStub.Deny<IWorkItemAccessService>()));
        var error = operation switch
        {
            "list" => (await service.GetFilesAsync(7, 20, "general", null)).ErrorType,
            "download" => (await service.DownloadAsync(7, 99)).ErrorType,
            "stream" => (await service.StreamDownloadAsync(7, 99)).ErrorType,
            "delete" => (await service.DeleteAsync(7, 99, 20)).ErrorType,
            _ => (await service.UploadAsync(7, new() { ProductId = 20, Module = "general", OriginalName = "fake.txt", MimeType = "text/plain", FileSize = 1 })).ErrorType
        };
        Assert.Equal(OperationErrorType.Unauthorized, error);
        Assert.Equal(new[] { 20 }, checkedScopes);
    }
}

public class InterfaceStub : DispatchProxy
{
    public Func<string, object?[]?, object?> Handler = null!;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!.Name, args);

    public static T Make<T>(Func<string, object?[]?, object?> handler) where T : class
    {
        var proxy = Create<T, InterfaceStub>();
        ((InterfaceStub)(object)proxy).Handler = handler;
        return proxy;
    }

    public static T Deny<T>() where T : class => Make<T>((name, _) => throw new Exception("Unexpected dependency operation: " + typeof(T).Name + "." + name));
}
