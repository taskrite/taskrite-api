using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.ForgotPassword.Models;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;

namespace TaskRite.Api.Tests;

// Real AuthService + DistributedRateLimiter, synthetic atomic store/repository; no SQL or network.
public sealed class AtomicAuthAdmissionTests
{
    [Theory]
    [InlineData("login", 10, 5)]
    [InlineData("login", 30, 5)]
    [InlineData("missing-user", 30, 5)]
    [InlineData("otp", 10, 5)]
    [InlineData("otp", 30, 5)]
    [InlineData("password", 30, 5)]
    // Resend also has a one-per-minute cooldown per identifier, so a burst admits a single email.
    [InlineData("resend", 30, 1)]
    public async Task Parallel_admission_bounds_actual_verification_entries_across_service_instances(string flow, int attempts, int limit)
    {
        var f = new Fixture { HoldVerification = true, MissingUser = flow == "missing-user" };
        var other = f.NewService();
        var pending = Enumerable.Range(0, attempts).Select(i => f.Attempt(flow, i % 2 == 0 ? f.Service : other)).ToArray();
        f.Release.TrySetResult();
        var outcomes = await Task.WhenAll(pending);
        Assert.Equal(limit, f.VerificationEntries);
        Assert.Equal(attempts - limit, outcomes.Count(x => x == OperationErrorType.TooManyRequests));
    }

    [Theory]
    [InlineData("login", 5)]
    [InlineData("otp", 5)]
    [InlineData("password", 5)]
    [InlineData("resend", 3)]
    public async Task Boundary_and_window_expiry(string flow, int limit)
    {
        var f = new Fixture();
        // Resend allows one email per minute (cooldown) and three per 15 minutes; step past the cooldown.
        void PassCooldown()
        {
            if (flow == "resend")
                f.Clock.UtcNow = f.Clock.UtcNow.AddSeconds(61);
        }
        for (var i = 0; i < limit; i++)
        {
            PassCooldown();
            Assert.NotEqual(OperationErrorType.TooManyRequests, await f.Attempt(flow));
        }
        Assert.Equal(limit, f.VerificationEntries);
        PassCooldown();
        Assert.Equal(OperationErrorType.TooManyRequests, await f.Attempt(flow));
        Assert.Equal(limit, f.VerificationEntries);
        f.Clock.UtcNow = f.Clock.UtcNow.AddMinutes(16);
        Assert.NotEqual(OperationErrorType.TooManyRequests, await f.Attempt(flow));
        Assert.Equal(limit + 1, f.VerificationEntries);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("otp")]
    [InlineData("password")]
    [InlineData("resend")]
    public async Task Increment_timeout_fails_closed_before_repository_or_crypto(string flow)
    {
        var f = new Fixture();
        f.Store.IncrementError = new TimeoutException("Synthetic timeout");
        Assert.Equal(OperationErrorType.TooManyRequests, await f.Attempt(flow));
        Assert.Equal(0, f.VerificationEntries);
        Assert.Equal(0, f.OtpMints);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("otp")]
    [InlineData("password")]
    [InlineData("resend")]
    public async Task Increment_error_fails_closed(string flow)
    {
        var f = new Fixture();
        f.Store.IncrementError = new InvalidOperationException("Synthetic outage");
        Assert.Equal(OperationErrorType.TooManyRequests, await f.Attempt(flow));
        Assert.Equal(0, f.VerificationEntries);
    }

    [Fact]
    public async Task Successful_password_checks_do_not_refund_the_attempt_budget()
    {
        var f = new Fixture { CorrectPassword = true };
        for (var i = 0; i < 5; i++)
            Assert.Equal(OperationErrorType.None, await f.Attempt("password"));
        Assert.Equal(OperationErrorType.TooManyRequests, await f.Attempt("password"));
        Assert.Equal(5, f.VerificationEntries);
        Assert.Equal(0, f.Store.Clears);
    }

    [Fact]
    public async Task Correct_login_preserves_independent_delivery_and_attempt_budgets()
    {
        var f = new Fixture { CorrectPassword = true };
        var first = await f.Service.LoginAsync(new() { Username = "alice", Password = Fixture.Password }, "ip-a");
        Assert.True(first.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(first.Value!.TempToken));
        f.CorrectPassword = false;
        for (var i = 0; i < 4; i++)
            Assert.Equal(OperationErrorType.Unauthorized, await f.Attempt("login"));
        Assert.Equal(OperationErrorType.TooManyRequests, await f.Attempt("login"));
        Assert.Equal(5, f.VerificationEntries);
        Assert.Equal(1, f.OtpMints);
        Assert.Equal(0, f.Store.Clears);
    }

    [Fact]
    public async Task Correct_login_delivery_remains_three_per_user_independent_of_IP()
    {
        var f = new Fixture { CorrectPassword = true };
        for (var i = 0; i < 3; i++)
            Assert.True((await f.Service.LoginAsync(new() { Username = "alice", Password = Fixture.Password }, "ip-" + i)).Succeeded);
        var denied = await f.Service.LoginAsync(new() { Username = "ALICE", Password = Fixture.Password }, "ip-new");
        Assert.Equal(OperationErrorType.TooManyRequests, denied.ErrorType);
        Assert.Equal(3, f.OtpMints);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("expired")]
    public async Task Invalid_OTP_never_mints_a_session(string state)
    {
        var f = new Fixture { OtpState = state };
        Assert.Equal(OperationErrorType.Unauthorized, await f.Attempt("otp"));
        Assert.Equal(1, f.VerificationEntries);
        Assert.Equal(0, f.RefreshWrites);
    }

    [Fact]
    public async Task Correct_OTP_is_single_use_and_does_not_refund_admission()
    {
        var f = new Fixture { OtpState = "valid" };
        var accepted = await f.Service.VerifyLoginOtpAsync(new() { TempToken = "otp-a", Code = "123456" }, "ip-a");
        Assert.True(accepted.Succeeded);
        Assert.NotNull(accepted.Value!.RefreshToken);
        for (var i = 0; i < 4; i++)
            Assert.Equal(OperationErrorType.Unauthorized, await f.Attempt("otp"));
        Assert.Equal(OperationErrorType.TooManyRequests, await f.Attempt("otp"));
        Assert.Equal(5, f.VerificationEntries);
        Assert.Equal(1, f.RefreshWrites);
        Assert.Equal(0, f.Store.Clears);
    }

    [Fact]
    public async Task Parallel_valid_OTP_has_one_session_and_at_most_five_claims()
    {
        var f = new Fixture { OtpState = "valid", HoldVerification = true };
        var work = Enumerable.Range(0, 30).Select(_ => f.Attempt("otp")).ToArray();
        f.Release.TrySetResult();
        var results = await Task.WhenAll(work);
        Assert.Equal(5, f.VerificationEntries);
        Assert.Equal(1, f.RefreshWrites);
        Assert.Single(results.Where(x => x == OperationErrorType.None));
    }

    [Fact]
    public async Task Same_normalized_user_IP_shares_budget_other_dimensions_and_policies_remain_separate()
    {
        var f = new Fixture { MissingUser = true };
        f.Options.Policies[RateLimitPolicyNames.AuthLogin] = new() { PermitLimit = 1 };
        Assert.False((await f.Service.LoginAsync(new() { Username = "alice", Password = "wrong" }, "ip-a")).Succeeded);
        var normalized = await f.Service.LoginAsync(new() { Username = " ALICE ", Password = "wrong" }, "IP-A");
        Assert.Equal(OperationErrorType.TooManyRequests, normalized.ErrorType);
        Assert.Equal(OperationErrorType.Unauthorized, (await f.Service.LoginAsync(new() { Username = "bob", Password = "wrong" }, "ip-a")).ErrorType);
        Assert.Equal(OperationErrorType.Unauthorized, (await f.Service.LoginAsync(new() { Username = "alice", Password = "wrong" }, "ip-b")).ErrorType);
        Assert.Equal(3, f.VerificationEntries);
        Assert.Equal(OperationErrorType.Unauthorized, await f.Attempt("otp")); // different policy, own window
    }

    [Fact]
    public async Task Correct_login_missing_user_and_wrong_password_contracts_remain_distinct_from_rate_limit()
    {
        var f = new Fixture { MissingUser = true };
        Assert.Equal(OperationErrorType.Unauthorized, await f.Attempt("login"));
        f.MissingUser = false;
        Assert.Equal(OperationErrorType.Unauthorized, await f.Attempt("login"));
        f.CorrectPassword = true;
        Assert.Equal(OperationErrorType.None, await f.Attempt("login"));
    }

    [Fact]
    public async Task Controller_preserves_429_and_retry_after_on_atomic_denial()
    {
        var f = new Fixture();
        f.Store.IncrementError = new TimeoutException("Synthetic timeout");
        var controller = new AuthController(
            f.Service,
            f.Limiter,
            new EnvironmentStub(),
            new ConfigurationBuilder().Build(),
            new TaskRiteMetrics(),
            NullLogger<AuthController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        var response = Assert.IsType<ObjectResult>(await controller.Login(new() { Username = "alice", Password = "wrong" }, default));
        Assert.Equal(429, response.StatusCode);
        Assert.Equal("60", controller.Response.Headers.RetryAfter.ToString());
        Assert.Equal(0, f.VerificationEntries);
    }

    [Fact]
    public async Task Successful_login_OTP_refresh_rotation_and_logout_keep_their_contract_ModelOnly()
    {
        var f = new Fixture { CorrectPassword = true, OtpState = "valid" };
        var login = await f.Service.LoginAsync(new() { Username = "alice", Password = Fixture.Password }, "ip-a");
        Assert.True(login.Succeeded);
        var otp = await f.Service.VerifyLoginOtpAsync(new() { TempToken = login.Value!.TempToken, Code = "123456" }, "ip-a");
        Assert.True(otp.Succeeded);
        var original = otp.Value!.RefreshToken;
        var rotated = await f.Service.RefreshTokenAsync(new() { RefreshToken = original }, "ip-a");
        Assert.True(rotated.Succeeded);
        Assert.NotEqual(original, rotated.Value!.RefreshToken);
        Assert.False((await f.Service.RefreshTokenAsync(new() { RefreshToken = original }, "ip-a")).Succeeded);
        Assert.True((await f.Service.LogoutAsync(7, new() { RefreshToken = rotated.Value.RefreshToken })).Succeeded);
        Assert.False((await f.Service.RefreshTokenAsync(new() { RefreshToken = rotated.Value.RefreshToken }, "ip-a")).Succeeded);
    }

    [Fact]
    public async Task OTP_token_and_IP_scope_remain_separate()
    {
        var f = new Fixture();
        f.Options.Policies[RateLimitPolicyNames.AuthLoginOtp] = new() { PermitLimit = 1 };
        Assert.Equal(OperationErrorType.Unauthorized, await f.Attempt("otp"));
        Assert.Equal(OperationErrorType.TooManyRequests, await f.Attempt("otp"));
        Assert.Equal(OperationErrorType.Unauthorized, (await f.Service.VerifyLoginOtpAsync(new() { TempToken = "otp-b", Code = "654321" }, "ip-a")).ErrorType);
        Assert.Equal(OperationErrorType.Unauthorized, (await f.Service.VerifyLoginOtpAsync(new() { TempToken = "otp-a", Code = "654321" }, "ip-b")).ErrorType);
        Assert.Equal(3, f.VerificationEntries);
    }

    [Fact]
    public async Task Standalone_IP_budget_cannot_be_bypassed_by_rotating_challenge_identifiers()
    {
        var f = new Fixture();
        f.Options.Policies[RateLimitPolicyNames.AuthLoginOtpIp] = new() { PermitLimit = 1 };
        Assert.Equal(OperationErrorType.Unauthorized, (await f.Service.VerifyLoginOtpAsync(new() { TempToken = "otp-first", Code = "654321" }, "ip-a")).ErrorType);
        Assert.Equal(OperationErrorType.TooManyRequests, (await f.Service.VerifyLoginOtpAsync(new() { TempToken = "otp-second", Code = "654321" }, "ip-a")).ErrorType);
        Assert.Equal(OperationErrorType.Unauthorized, (await f.Service.VerifyLoginOtpAsync(new() { TempToken = "otp-third", Code = "654321" }, "ip-b")).ErrorType);
        Assert.Equal(2, f.VerificationEntries);
    }

    [Fact]
    public async Task Incomplete_login_payload_is_validation_without_credential_work()
    {
        var f = new Fixture();
        Assert.Equal(OperationErrorType.Validation, (await f.Service.LoginAsync(null!, "ip-a")).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await f.Service.LoginAsync(new(), "ip-a")).ErrorType);
        Assert.Equal(0, f.VerificationEntries);
    }

    [Theory]
    [InlineData("alice")]
    [InlineData("alice@fixture.invalid")]
    public async Task One_address_cannot_lock_the_owner_out_from_another(string attackedName)
    {
        var f = new Fixture();
        for (var i = 0; i < 40; i++)
            await f.Service.LoginAsync(new() { Username = attackedName, Password = "wrong" }, "attacker");
        Assert.Equal(5, f.VerificationEntries);
        f.CorrectPassword = true;
        Assert.True((await f.Service.LoginAsync(new() { Username = "alice", Password = Fixture.Password }, "owner")).Succeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_rotating_IPs_still_exhausts_identifier_budget(bool missing)
    {
        var f = new Fixture { MissingUser = missing };
        var results = await Task.WhenAll(Enumerable.Range(0, 75).Select(i => f.Service.LoginAsync(new() { Username = "alice", Password = "wrong" }, "ip-" + i)));
        Assert.Equal(25, results.Count(x => x.ErrorType == OperationErrorType.TooManyRequests));
        Assert.Equal(50, f.VerificationEntries);
        f.Clock.UtcNow = f.Clock.UtcNow.AddMinutes(11);
        Assert.NotEqual(OperationErrorType.TooManyRequests, (await f.Service.LoginAsync(new() { Username = "alice", Password = "wrong" }, "fresh-ip")).ErrorType);
    }

    [Fact]
    public async Task Login_rotating_identifiers_exhausts_shared_IP_budget()
    {
        var f = new Fixture { MissingUser = true };
        var results = await Task.WhenAll(Enumerable.Range(0, 80).Select(i => f.Service.LoginAsync(new() { Username = "unknown-" + i, Password = "wrong" }, "same-ip")));
        Assert.Equal(50, results.Count(x => x.ErrorType == OperationErrorType.TooManyRequests));
        Assert.Equal(30, f.VerificationEntries);
    }

    [Fact]
    public async Task Login_aliases_share_account_budget_before_password_work()
    {
        var f = new Fixture();
        var results = await Task.WhenAll(Enumerable.Range(0, 65).Select(i => f.Service.LoginAsync(
            new() { Username = i % 2 == 0 ? "alice" : "alice@fixture.invalid", Password = "wrong" },
            "ip-" + i)));
        Assert.Equal(50, results.Count(x => x.ErrorType == OperationErrorType.Unauthorized));
        Assert.Equal(15, results.Count(x => x.ErrorType == OperationErrorType.TooManyRequests));
    }

    [Theory]
    [InlineData("send")]
    [InlineData("verify")]
    [InlineData("reset")]
    public async Task Recovery_rotating_IPs_cannot_bypass_budget_and_window_recovers(string flow)
    {
        var f = new Fixture();
        var repo = RemediationProxy.Stub<IForgotPasswordRepository>((method, _) => method switch
        {
            "GetUserByEmailAsync" => Task.FromResult<ForgotPasswordUser?>(null),
            "VerifyCodeAsync" => Task.FromResult<int?>(null),
            "CompletePasswordResetAsync" => Task.FromResult<string?>("Invalid recovery challenge."),
            _ => throw new InvalidOperationException("Unexpected recovery I/O: " + method)
        });
        var svc = new ForgotPasswordService(repo,
            RemediationProxy.Stub<IForgotPasswordEmailSender>((_, _) => throw new InvalidOperationException("No real delivery")), f.Limiter);
        async Task<OperationErrorType> Attempt(int i) => flow switch
        {
            "send" => (await svc.SendCodeAsync(new() { Email = "synthetic@example.invalid" }, "ip-" + i)).ErrorType,
            "verify" => (await svc.VerifyCodeAsync(new() { Email = "synthetic@example.invalid", Code = "123456" }, "ip-" + i)).ErrorType,
            _ => (await svc.ResetPasswordAsync(
                new() { Email = "synthetic@example.invalid", ResetToken = "synthetic", NewPassword = "Synthetic-password-1!", ConfirmPassword = "Synthetic-password-1!" },
                "ip-" + i)).ErrorType
        };
        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(Attempt));
        Assert.Equal(25, results.Count(x => x == OperationErrorType.TooManyRequests));
        Assert.Equal(0, f.Store.Clears);
        f.Clock.UtcNow = f.Clock.UtcNow.AddMinutes(16);
        Assert.NotEqual(OperationErrorType.TooManyRequests, await Attempt(31));
    }

    private sealed class Fixture
    {
        public const string Password = "Synthetic-password-1!";
        private static readonly string PasswordHash = PasswordHasher.HashPassword(Password);
        public readonly AtomicStore Store = new();
        public readonly Clock Clock = new();
        public readonly DistributedRateLimitOptions Options = new();
        public readonly DistributedRateLimiter Limiter;
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AuthService Service { get; }
        public bool HoldVerification, MissingUser, CorrectPassword;
        public string OtpState = "wrong";
        public int VerificationEntries, OtpMints, RefreshWrites;
        private int _claimed, _rawSequence;
        private readonly Dictionary<string, bool> _sessions = new();

        public Fixture()
        {
            Limiter = new(Store, Clock, new Monitor(Options), NullLogger<DistributedRateLimiter>.Instance);
            Service = NewService();
        }

        public AuthService NewService() => new(RemediationProxy.Stub<IAuthRepository>(Repository),
            RemediationProxy.Stub<IAuthEmailSender>((_, _) => Task.CompletedTask), Limiter,
            RemediationProxy.Stub<IAuthTokenService>((method, _) => method == "GenerateRefreshToken"
                ? Convert.ToBase64String(Enumerable.Repeat((byte)Interlocked.Increment(ref _rawSequence), 64).ToArray())
                : "synthetic-access"),
            RemediationProxy.Stub<IEntitlementService>((_, _) => throw new InvalidOperationException("Unexpected entitlement I/O")), new ConfigurationBuilder().Build());

        public async Task<OperationErrorType> Attempt(string flow, AuthService? service = null)
        {
            service ??= Service;
            return flow switch
            {
                "login" or "missing-user" => (await service.LoginAsync(new() { Username = "alice", Password = CorrectPassword ? Password : "wrong" }, "ip-a")).ErrorType,
                "otp" => (await service.VerifyLoginOtpAsync(new() { TempToken = "otp-a", Code = "123456" }, "ip-a")).ErrorType,
                "password" => (await service.VerifyPasswordAsync(7, new() { Password = CorrectPassword ? Password : "wrong" }, "ip-a")).ErrorType,
                "resend" => (await service.ResendVerificationAsync(new() { Username = "alice" }, "ip-a")).ErrorType,
                _ => throw new ArgumentException(flow)
            };
        }

        private async Task Enter()
        {
            Interlocked.Increment(ref VerificationEntries);
            if (HoldVerification)
                await Release.Task;
        }

        private async Task<AuthUserRecord?> LoginUser()
        {
            await Enter();
            return MissingUser
                ? null
                : new() { UserId = 7, Username = "alice", Email = "alice@fixture.invalid", PasswordHash = PasswordHash, IsActive = true, IsEmailVerified = true };
        }

        private async Task<(string PasswordHash, bool IsActive)?> PasswordUser()
        {
            await Enter();
            return (PasswordHash, true);
        }

        private async Task<int?> ClaimOtp()
        {
            await Enter();
            return OtpState == "valid" && Interlocked.CompareExchange(ref _claimed, 1, 0) == 0 ? 7 : null;
        }

        private async Task<AuthVerificationUserRecord?> VerificationUser()
        {
            await Enter();
            return null;
        }

        private object? Repository(string method, object?[] args) => method switch
        {
            "GetUserForLoginAsync" => LoginUser(),
            "GetPasswordVerificationUserAsync" => PasswordUser(),
            "ClaimLoginOtpAsync" => ClaimOtp(),
            "GetUserForVerificationAsync" => VerificationUser(),
            "CreateLoginOtpAsync" => MintOtp(),
            "GetActiveSmtpSettingsAsync" => Task.FromResult<AuthSmtpSettings?>(new()),
            "GetOtpUserAsync" => Task.FromResult<AuthOtpUserRecord?>(new() { UserId = 7, Username = "alice", Email = "alice@fixture.invalid" }),
            "CreateRefreshTokenAsync" => WriteRefresh((string)args[1]!),
            "RotateRefreshTokenAsync" => Rotate((string)args[0]!, (string)args[1]!),
            "RevokeRefreshTokenAsync" => Revoke((string)args[0]!),
            _ => throw new InvalidOperationException("Unexpected repository call: " + method)
        };

        private Task MintOtp()
        {
            Interlocked.Increment(ref OtpMints);
            return Task.CompletedTask;
        }

        private Task<Guid> WriteRefresh(string stored)
        {
            lock (_sessions)
                _sessions[stored] = true;
            Interlocked.Increment(ref RefreshWrites);
            return Task.FromResult(Guid.NewGuid());
        }

        private Task<(AuthRefreshUserRecord? User, bool Revoked)> Rotate(string oldValue, string newValue)
        {
            lock (_sessions)
            {
                if (!_sessions.TryGetValue(oldValue, out var live) || !live)
                    return Task.FromResult<(AuthRefreshUserRecord?, bool)>((null, false));
                _sessions[oldValue] = false;
                _sessions[newValue] = true;
                return Task.FromResult<(AuthRefreshUserRecord?, bool)>((new() { UserId = 7, Username = "alice", AuthSessionId = Guid.NewGuid() }, true));
            }
        }

        private Task<bool> Revoke(string value)
        {
            lock (_sessions)
            {
                var live = _sessions.TryGetValue(value, out var active) && active;
                if (live)
                    _sessions[value] = false;
                return Task.FromResult(live);
            }
        }
    }

    private sealed class AtomicStore : IRateLimitCounterStore
    {
        private readonly ConcurrentDictionary<string, RateLimitCounterSnapshot> _rows = new();
        private readonly object _gate = new();
        public Exception? IncrementError;
        public int Clears;

        public async Task<RateLimitCounterSnapshot?> GetAsync(string key, DateTimeOffset now, CancellationToken ct = default)
        {
            _rows.TryGetValue(key, out var row);
            await Task.Yield();
            return row?.ExpiresAt > now ? row : null;
        }

        public async Task<RateLimitCounterSnapshot> IncrementAsync(string key, DateTimeOffset now, TimeSpan window, CancellationToken ct = default)
        {
            await Task.Yield();
            if (IncrementError != null)
                throw IncrementError;
            lock (_gate)
            {
                _rows.TryGetValue(key, out var row);
                return _rows[key] = row == null || row.ExpiresAt <= now ? new(1, now.Add(window)) : row with { Count = row.Count + 1 };
            }
        }

        public Task ClearAsync(string key, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Clears++;
                _rows.TryRemove(key, out _);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class Clock : IRateLimitClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class Monitor(DistributedRateLimitOptions value) : IOptionsMonitor<DistributedRateLimitOptions>
    {
        public DistributedRateLimitOptions CurrentValue => value;
        public DistributedRateLimitOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<DistributedRateLimitOptions, string?> listener) => null;
    }

    private sealed class EnvironmentStub : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "Synthetic";
        public string WebRootPath { get; set; } = "";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
