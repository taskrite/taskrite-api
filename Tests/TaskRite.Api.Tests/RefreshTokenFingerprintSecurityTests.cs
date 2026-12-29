using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Common.Middleware;
using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RefreshTokenFingerprintSecurityTests
{
    // Synthetic deterministic fixtures, never deployment keys or tokens.
    private static string Raw(byte seed) => Convert.ToBase64String(Enumerable.Repeat(seed, 64).ToArray());
    private static string Sha(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();

    private static IConfiguration Config(Action<Dictionary<string, string?>>? edit = null)
    {
        var d = new Dictionary<string, string?>
        {
            ["Auth:RefreshTokens:Mode"] = "HmacV1",
            ["Auth:RefreshTokens:ActiveKeyId"] = "test1",
            ["Auth:RefreshTokens:Keys:test1"] = Convert.ToBase64String(Enumerable.Repeat((byte)0x53, 32).ToArray())
        };
        edit?.Invoke(d);
        return new ConfigurationBuilder().AddInMemoryCollection(d).Build();
    }

    [Fact]
    public async Task StoredShaDigestCannotBeUsedAsBearer()
    {
        var store = new Store();
        var digest = Sha(Raw(1));
        store.Add(digest);
        var result = await Service(store, Config()).RefreshTokenAsync(new() { RefreshToken = digest }, "synthetic-ip");
        Assert.False(result.Succeeded);
        Assert.Equal(0, store.Rotations);
    }

    [Fact]
    public async Task OtpWritesOnlyFingerprintAndReturnsOriginalBearerOnce()
    {
        var config = Config();
        var policy = new RefreshTokenFingerprintPolicy(config);
        var store = new Store();
        var result = await Service(store, config).VerifyLoginOtpAsync(new() { TempToken = "synthetic-otp", Code = "123456" }, "synthetic-ip");
        Assert.True(result.Succeeded);
        Assert.True(RefreshTokenFingerprintPolicy.IsCanonicalBearer(result.Value!.RefreshToken));
        Assert.True(policy.Matches(result.Value.RefreshToken!, store.LastWrite!));
        Assert.False(store.LastWrite == result.Value.RefreshToken);
        Assert.False(store.LastWrite == Sha(result.Value.RefreshToken!));
    }

    [Fact]
    public void HmacIsDeterministicKeyAndVersionBoundAndNotLegacySha()
    {
        var p = new RefreshTokenFingerprintPolicy(Config());
        var raw = Raw(3);
        var stored = p.ForWrite(raw);
        Assert.True(stored == p.ForWrite(raw));
        Assert.True(p.Matches(raw, stored));
        Assert.DoesNotContain(raw, stored);
        var other = new RefreshTokenFingerprintPolicy(Config(d => d["Auth:RefreshTokens:Keys:test1"] = Convert.ToBase64String(Enumerable.Repeat((byte)0x54, 32).ToArray())));
        Assert.False(other.Matches(raw, stored));
        Assert.False(p.Matches(Raw(4), stored));
        Assert.False(p.Matches(raw, stored.Replace("rtf:v1:", "rtf:v2:")));
        Assert.Empty(p.ForLookup(stored));
        Assert.Throws<InvalidOperationException>(() => p.RequireWriteLocator(raw));
    }

    [Theory]
    [InlineData("missing-key")]
    [InlineData("short-key")]
    [InlineData("bad-base64")]
    [InlineData("bad-id")]
    [InlineData("unknown-mode")]
    [InlineData("bad-bool")]
    [InlineData("deadline-missing")]
    [InlineData("deadline-too-long")]
    public void InvalidProtectionConfigurationFailsClosedWithoutDisclosingValues(string variant)
    {
        const string sensitive = "synthetic-not-a-key-do-not-echo";
        var c = Config(d =>
        {
            switch (variant)
            {
                case "missing-key":
                    d.Remove("Auth:RefreshTokens:Keys:test1");
                    break;
                case "short-key":
                    d["Auth:RefreshTokens:Keys:test1"] = Convert.ToBase64String(new byte[3]);
                    break;
                case "bad-base64":
                    d["Auth:RefreshTokens:Keys:test1"] = sensitive;
                    break;
                case "bad-id":
                    d["Auth:RefreshTokens:ActiveKeyId"] = "bad:key";
                    break;
                case "unknown-mode":
                    d["Auth:RefreshTokens:Mode"] = "hmac-fallback";
                    break;
                case "bad-bool":
                    d["Auth:RefreshTokens:LegacyReadEnabled"] = "yes";
                    break;
                case "deadline-missing":
                    d["Auth:RefreshTokens:LegacyReadEnabled"] = "true";
                    break;
                case "deadline-too-long":
                    Window(d);
                    d["Auth:RefreshTokens:LegacyReadUntilUtc"] = "2030-01-10T00:00:00Z";
                    break;
            }
        });
        var error = Assert.Throws<InvalidOperationException>(() => new RefreshTokenFingerprintPolicy(c));
        Assert.DoesNotContain(sensitive, error.ToString());
        Assert.DoesNotContain("test1", error.Message);
    }

    [Fact]
    public void KeyRotationLooksUpPreviousKeysButWritesOnlyActiveKey()
    {
        var old = new RefreshTokenFingerprintPolicy(Config());
        var raw = Raw(5);
        var stored = old.ForWrite(raw);
        var next = new RefreshTokenFingerprintPolicy(Config(d =>
        {
            d["Auth:RefreshTokens:ActiveKeyId"] = "test2";
            d["Auth:RefreshTokens:Keys:test2"] = Convert.ToBase64String(Enumerable.Repeat((byte)0x55, 32).ToArray());
        }));
        Assert.Contains(stored, next.ForLookup(raw));
        Assert.True(next.Matches(raw, stored));
        Assert.StartsWith("rtf:v1:test2:", next.ForWrite(raw));
        Assert.Throws<InvalidOperationException>(() => next.RequireWriteLocator(stored));
    }

    [Fact]
    public void PreparationNeedsNoHmacSecretOrNewSchemaAndNeverWritesRaw()
    {
        var p = new RefreshTokenFingerprintPolicy(new ConfigurationBuilder().Build());
        var raw = Raw(6);
        Assert.False(p.UseHmac);
        Assert.True(p.ForWrite(raw) == Sha(raw));
        Assert.Single(p.ForLookup(raw));
        Assert.Throws<InvalidOperationException>(() => p.RequireWriteLocator(raw));
    }

    [Fact]
    public void LegacyWindowHasAnExactUtcEndAndNoDigestAsBearerFallback()
    {
        var clock = new Clock(new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var p = new RefreshTokenFingerprintPolicy(Config(Window), clock);
        var raw = Raw(7);
        Assert.Equal(3, p.ForLookup(raw).Count);
        Assert.Contains(raw, p.ForLookup(raw));
        Assert.Contains(Sha(raw), p.ForLookup(raw));
        Assert.Empty(p.ForLookup(Sha(raw)));
        Assert.Empty(p.ForLookup(p.ForWrite(raw)));
        clock.Now = clock.Now.AddDays(1);
        Assert.False(p.LegacyReadsAllowed);
        Assert.Single(p.ForLookup(raw));
        Assert.Throws<InvalidOperationException>(() => p.RequireLookupLocator(raw));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("security-version")]
    [InlineData("wrong-key")]
    public async Task InvalidSessionStatesNeverProduceAReplacement(string state)
    {
        var c = Config();
        var p = new RefreshTokenFingerprintPolicy(c);
        var store = new Store();
        var raw = Raw(8);
        var row = store.Add(p.ForWrite(raw));
        if (state == "expired")
            row.Expired = true;
        if (state == "revoked")
            row.Revoked = true;
        if (state == "security-version")
            store.SecurityVersion++;
        if (state == "wrong-key")
            c = Config(d => d["Auth:RefreshTokens:Keys:test1"] = Convert.ToBase64String(Enumerable.Repeat((byte)0x56, 32).ToArray()));
        var result = await Service(store, c).RefreshTokenAsync(new() { RefreshToken = raw }, "synthetic-ip");
        Assert.False(result.Succeeded);
        Assert.Null(store.LastWrite);
    }

    [Fact]
    public async Task ConcurrentRefreshHasOneWinnerAndReplayDoesNotRevokeAnotherDevice_ModelOnly()
    {
        var c = Config();
        var p = new RefreshTokenFingerprintPolicy(c);
        var store = new Store();
        var raw = Raw(9);
        var other = Raw(10);
        store.Add(p.ForWrite(raw));
        var device2 = store.Add(p.ForWrite(other));
        var service = Service(store, c);
        var outcomes = await Task.WhenAll(
            service.RefreshTokenAsync(new() { RefreshToken = raw }, "synthetic-ip"),
            service.RefreshTokenAsync(new() { RefreshToken = raw }, "synthetic-ip"));
        Assert.Single(outcomes.Where(x => x.Succeeded));
        Assert.False(device2.Revoked);
        Assert.False((await service.RefreshTokenAsync(new() { RefreshToken = raw }, "synthetic-ip")).Succeeded);
        Assert.True((await service.RefreshTokenAsync(new() { RefreshToken = other }, "synthetic-ip")).Succeeded);
    }

    [Fact]
    public async Task TwoDevicesRotateIndependentlyAndLogoutIsSessionScoped_ModelOnly()
    {
        var c = Config();
        var p = new RefreshTokenFingerprintPolicy(c);
        var store = new Store();
        var a = Raw(11);
        var b = Raw(12);
        store.Add(p.ForWrite(a));
        var second = store.Add(p.ForWrite(b));
        var service = Service(store, c);
        await service.LogoutAsync(1, new() { RefreshToken = a });
        Assert.False(second.Revoked);
        Assert.False((await service.RefreshTokenAsync(new() { RefreshToken = a }, "synthetic-ip")).Succeeded);
        Assert.True((await service.RefreshTokenAsync(new() { RefreshToken = b }, "synthetic-ip")).Succeeded);
    }

    [Fact]
    public async Task StoreFailureDoesNotReturnReplacementOrConsumeOldToken_ModelOnly()
    {
        var c = Config();
        var p = new RefreshTokenFingerprintPolicy(c);
        var store = new Store { FailWrite = true };
        var raw = Raw(13);
        var row = store.Add(p.ForWrite(raw));
        await Assert.ThrowsAsync<IOException>(() => Service(store, c).RefreshTokenAsync(new() { RefreshToken = raw }, "synthetic-ip"));
        Assert.False(row.Revoked);
        Assert.Null(store.LastWrite);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundedLegacyRawAndShaRotateToHmacWithoutChangingSession_ModelOnly(bool rawStorage)
    {
        var now = DateTimeOffset.UtcNow;
        var config = Config(d =>
        {
            d["Auth:RefreshTokens:LegacyReadEnabled"] = "true";
            d["Auth:RefreshTokens:LegacyReadStartedUtc"] = now.AddMinutes(-1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
            d["Auth:RefreshTokens:LegacyReadUntilUtc"] = now.AddMinutes(5).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
        });
        var policy = new RefreshTokenFingerprintPolicy(config);
        var raw = Raw(14);
        var store = new Store();
        var previous = store.Add(rawStorage ? raw : Sha(raw));
        var result = await Service(store, config).RefreshTokenAsync(new() { RefreshToken = raw }, "synthetic-ip");
        Assert.True(result.Succeeded);
        Assert.True(previous.Revoked);
        Assert.True(policy.Matches(result.Value!.RefreshToken!, store.LastWrite!));
        Assert.True(store.SessionFor(store.LastWrite!) == previous.Session);
        Assert.False((await Service(store, config).RefreshTokenAsync(new() { RefreshToken = Sha(raw) }, "synthetic-ip")).Succeeded);
    }

    [Fact]
    public async Task RepositoryRejectsRawWriteBeforeConstructingAConnection()
    {
        var config = Config(d => d["ConnectionStrings:Default"] = "deliberately-invalid-connection-string");
        var repo = new AuthRepository(config);
        var raw = Raw(15);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repo.CreateRefreshTokenAsync(1, raw, DateTime.Now.AddDays(1), "synthetic-ip"));
        Assert.DoesNotContain(raw, error.ToString());
    }

    [Fact]
    public async Task ControllerFailureIsLoggedByTypeAndDoesNotRevealTokenFingerprintOrSecret()
    {
        var raw = Raw(16);
        var fingerprint = new RefreshTokenFingerprintPolicy(Config()).ForWrite(raw);
        const string marker = "synthetic-secret-marker";
        var http = new DefaultHttpContext();
        http.Request.Path = "/api/auth/refresh";
        http.Response.Body = new MemoryStream();
        var controller = new AuthController(Proxy<IAuthService>.Make((m, a) => throw new IOException(raw + fingerprint + marker)),
            Proxy<IDistributedRateLimiter>.Make((m, a) => throw new Exception("No limiter in controller path")),
            Proxy<IWebHostEnvironment>.Make((m, a) => "Testing"), Config(), new TaskRiteMetrics(), NullLogger<AuthController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = http } };
        var log = new CapturedLog();
        await new AdminErrorEventCaptureMiddleware(_ => controller.RefreshToken(new() { RefreshToken = raw }, default),
            Config(d => d["ConnectionStrings:Default"] = "deliberately-invalid-connection-string"), log).InvokeAsync(http);
        Assert.Equal(500, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        var json = await new StreamReader(http.Response.Body).ReadToEndAsync();
        Assert.Contains("server-error", json);
        Assert.Contains(nameof(IOException), log.Text);
        foreach (var output in new[] { json, log.Text })
        {
            Assert.DoesNotContain(raw, output);
            Assert.DoesNotContain(fingerprint, output);
            Assert.DoesNotContain(marker, output);
        }
    }

    private sealed class CapturedLog : ILogger<AdminErrorEventCaptureMiddleware>
    {
        public string Text { get; private set; } = "";
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter)
            => Text += formatter(state, error) + error + "\n";
    }

    [Fact]
    public async Task IndependentDevicesCanRefreshAtTheSameTime_ModelOnly()
    {
        var config = Config();
        var p = new RefreshTokenFingerprintPolicy(config);
        var store = new Store();
        var a = Raw(17);
        var b = Raw(18);
        var one = store.Add(p.ForWrite(a));
        var two = store.Add(p.ForWrite(b));
        var service = Service(store, config);
        var result = await Task.WhenAll(
            service.RefreshTokenAsync(new() { RefreshToken = a }, "synthetic-ip"),
            service.RefreshTokenAsync(new() { RefreshToken = b }, "synthetic-ip"));
        Assert.All(result, r => Assert.True(r.Succeeded));
        Assert.NotEqual(one.Session, two.Session);
    }

    [Fact]
    public async Task SecurityVersionInvalidatesAllModeledSessions()
    {
        var config = Config();
        var p = new RefreshTokenFingerprintPolicy(config);
        var store = new Store();
        var a = Raw(19);
        var b = Raw(20);
        store.Add(p.ForWrite(a));
        store.Add(p.ForWrite(b));
        store.SecurityVersion++;
        Assert.False((await Service(store, config).RefreshTokenAsync(new() { RefreshToken = a }, "synthetic-ip")).Succeeded);
        Assert.False((await Service(store, config).RefreshTokenAsync(new() { RefreshToken = b }, "synthetic-ip")).Succeeded);
    }

    [Fact]
    public async Task RevokeRefreshRaceLeavesNoModeledActiveSession()
    {
        var config = Config();
        var p = new RefreshTokenFingerprintPolicy(config);
        var store = new Store();
        var raw = Raw(21);
        var row = store.Add(p.ForWrite(raw));
        var service = Service(store, config);
        await Task.WhenAll(service.RefreshTokenAsync(new() { RefreshToken = raw }, "synthetic-ip"), service.LogoutAsync(1, new() { RefreshToken = raw }));
        Assert.False(store.ActiveInSession(row.Session));
    }

    private static void Window(Dictionary<string, string?> d)
    {
        d["Auth:RefreshTokens:LegacyReadEnabled"] = "true";
        d["Auth:RefreshTokens:LegacyReadStartedUtc"] = "2030-01-01T00:00:00Z";
        d["Auth:RefreshTokens:LegacyReadUntilUtc"] = "2030-01-02T00:00:00Z";
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static AuthService Service(Store store, IConfiguration config)
    {
        var repository = Proxy<IAuthRepository>.Make(store.Call);
        var limiter = Proxy<IDistributedRateLimiter>.Make((m, a) => m == "ClearAsync" ? Task.CompletedTask : Task.FromResult(RateLimitDecision.Allowed("synthetic", "synthetic")));
        var tokens = Proxy<IAuthTokenService>.Make((m, a) => m == "GenerateRefreshToken" ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)) : "synthetic-access");
        return new(repository, Proxy<IAuthEmailSender>.Make((m, a) => throw new Exception("No email expected")), limiter, tokens,
            Proxy<IEntitlementService>.Make((m, a) => throw new Exception("No entitlement I/O expected")), config);
    }

    public class Proxy<T> : DispatchProxy where T : class
    {
        private Func<string, object?[]?, object?> _call = null!;

        public static T Make(Func<string, object?[]?, object?> call)
        {
            var p = Create<T, Proxy<T>>();
            ((Proxy<T>)(object)p)._call = call;
            return p;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _call(targetMethod!.Name, args);
    }

    private sealed class Row
    {
        public Guid Session = Guid.NewGuid();
        public bool Revoked, Expired;
        public long Version;
    }

    private sealed class Store
    {
        private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
        private readonly SemaphoreSlim _lock = new(1);
        public int Rotations;
        public string? LastWrite;
        public bool FailWrite;
        public long SecurityVersion;

        public Row Add(string locator)
        {
            var row = new Row { Version = SecurityVersion };
            _rows.Add(locator, row);
            return row;
        }

        public Guid SessionFor(string locator) => _rows[locator].Session;
        public bool ActiveInSession(Guid session) => _rows.Values.Any(r => r.Session == session && !r.Revoked && !r.Expired && r.Version == SecurityVersion);

        public object? Call(string method, object?[]? args)
        {
            var a = args!;
            return method switch
            {
                "ClaimLoginOtpAsync" => Task.FromResult<int?>(1),
                "GetOtpUserAsync" => Task.FromResult<AuthOtpUserRecord?>(new() { UserId = 1, Username = "synthetic", RoleId = 2 }),
                "CreateRefreshTokenAsync" => Create((string)a[1]!),
                "RotateRefreshTokenAsync" => Rotate((string)a[0]!, (string)a[1]!),
                "RevokeRefreshTokenAsync" => Revoke((string)a[0]!),
                _ => throw new InvalidOperationException("Unexpected offline repository call")
            };
        }

        private Task<Guid> Create(string value)
        {
            LastWrite = value;
            return Task.FromResult(Add(value).Session);
        }

        private async Task<(AuthRefreshUserRecord? User, bool Revoked)> Rotate(string old, string next)
        {
            await Task.Yield();
            await _lock.WaitAsync();
            try
            {
                Rotations++;
                if (!_rows.TryGetValue(old, out var r) || r.Revoked || r.Expired || r.Version != SecurityVersion)
                    return (null, false);
                if (FailWrite)
                    throw new IOException("Synthetic write failure");
                _rows.Add(next, new Row { Session = r.Session, Version = r.Version });
                r.Revoked = true;
                LastWrite = next;
                return (new() { UserId = 1, Username = "synthetic", RoleId = 2, AuthSessionId = r.Session, AuthSecurityVersion = r.Version }, true);
            }
            finally
            {
                _lock.Release();
            }
        }

        private async Task<bool> Revoke(string value)
        {
            await _lock.WaitAsync();
            try
            {
                if (!_rows.TryGetValue(value, out var row))
                    return false;
                var found = false;
                foreach (var r in _rows.Values.Where(r => r.Session == row.Session && !r.Revoked))
                {
                    r.Revoked = true;
                    found = true;
                }
                return found;
            }
            finally
            {
                _lock.Release();
            }
        }
    }
}
