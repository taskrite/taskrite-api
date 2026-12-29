using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Security.RateLimiting;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DistributedRateLimitingTests
{
    [Fact]
    public async Task CountersAreSharedAcrossLimiterInstances()
    {
        var store = new InMemoryRateLimitCounterStore();
        var first = CreateLimiter(store);
        var second = CreateLimiter(store);
        var dimensions = Dimensions("user@example.test", "10.0.0.1");

        Assert.True((await first.ConsumeAsync(RateLimitPolicyNames.AuthLogin, dimensions, 3, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.True((await first.ConsumeAsync(RateLimitPolicyNames.AuthLogin, dimensions, 3, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.True((await second.ConsumeAsync(RateLimitPolicyNames.AuthLogin, dimensions, 3, TimeSpan.FromMinutes(1))).IsAllowed);

        var denied = await second.ConsumeAsync(RateLimitPolicyNames.AuthLogin, dimensions, 3, TimeSpan.FromMinutes(1));
        Assert.False(denied.IsAllowed);
        Assert.True(denied.RetryAfterSeconds > 0);
    }

    [Fact]
    public async Task ConcurrentRequestsCannotBypassLimit()
    {
        var limiter = CreateLimiter(new InMemoryRateLimitCounterStore());
        var dimensions = Dimensions("portal-key", "10.0.0.2");

        var decisions = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(_ => limiter.ConsumeAsync(RateLimitPolicyNames.CustomerPortalSession, dimensions, 5, TimeSpan.FromMinutes(1))));

        Assert.Equal(5, decisions.Count(decision => decision.IsAllowed));
        Assert.Equal(45, decisions.Count(decision => !decision.IsAllowed));
    }

    [Fact]
    public async Task WindowExpiryAllowsNewRequests()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        var limiter = CreateLimiter(new InMemoryRateLimitCounterStore(), clock);
        var dimensions = Dimensions("user@example.test", "10.0.0.3");

        Assert.True((await limiter.ConsumeAsync(RateLimitPolicyNames.ForgotPasswordSendCode, dimensions, 1, TimeSpan.FromSeconds(10))).IsAllowed);
        Assert.False((await limiter.ConsumeAsync(RateLimitPolicyNames.ForgotPasswordSendCode, dimensions, 1, TimeSpan.FromSeconds(10))).IsAllowed);

        clock.UtcNow = clock.UtcNow.AddSeconds(11);
        Assert.True((await limiter.ConsumeAsync(RateLimitPolicyNames.ForgotPasswordSendCode, dimensions, 1, TimeSpan.FromSeconds(10))).IsAllowed);
    }

    [Fact]
    public async Task AccountAndIpDimensionsAreIsolated()
    {
        var limiter = CreateLimiter(new InMemoryRateLimitCounterStore());

        Assert.True((await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, Dimensions("alice", "10.0.0.4"), 1, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.False((await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, Dimensions("alice", "10.0.0.4"), 1, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.True((await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, Dimensions("bob", "10.0.0.4"), 1, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.True((await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, Dimensions("alice", "10.0.0.5"), 1, TimeSpan.FromMinutes(1))).IsAllowed);
    }

    [Fact]
    public async Task DimensionValuesAreNormalized()
    {
        var limiter = CreateLimiter(new InMemoryRateLimitCounterStore());

        Assert.True((await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, Dimensions(" User@Example.Test ", "10.0.0.6"), 1, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.False((await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, Dimensions("user@example.test", "10.0.0.6"), 1, TimeSpan.FromMinutes(1))).IsAllowed);
    }

    [Fact]
    public async Task StoreOutageFailsClosedForHighRiskEndpoints()
    {
        var limiter = CreateLimiter(new ThrowingRateLimitCounterStore(), new FakeClock(DateTimeOffset.UtcNow), new DistributedRateLimitOptions
        {
            DenyOnStoreFailure = true,
            StoreFailureRetryAfterSeconds = 60
        });

        var decision = await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, Dimensions("alice", "10.0.0.7"), 5, TimeSpan.FromMinutes(1));

        Assert.False(decision.IsAllowed);
        Assert.True(decision.StoreUnavailable);
        Assert.Equal(60, decision.RetryAfterSeconds);
    }

    [Fact]
    public async Task CheckDoesNotIncrementFailedAttemptCounter()
    {
        var limiter = CreateLimiter(new InMemoryRateLimitCounterStore());
        var dimensions = Dimensions("alice", "10.0.0.8");

        Assert.True((await limiter.CheckAsync(RateLimitPolicyNames.AuthLogin, dimensions, 1, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.True((await limiter.CheckAsync(RateLimitPolicyNames.AuthLogin, dimensions, 1, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.True((await limiter.ConsumeAsync(RateLimitPolicyNames.AuthLogin, dimensions, 1, TimeSpan.FromMinutes(1))).IsAllowed);
        Assert.False((await limiter.CheckAsync(RateLimitPolicyNames.AuthLogin, dimensions, 1, TimeSpan.FromMinutes(1))).IsAllowed);
    }

    [Fact]
    public void ClientIpIsTakenFromTrustedForwardedHeadersPipelineOnly()
    {
        var root = TestPaths.RepositoryRoot;
        var authController = File.ReadAllText(Path.Combine(root, "Controllers", "AuthController.cs"));
        var network = File.ReadAllText(Path.Combine(root, "Extensions", "NetworkExtensions.cs"));
        var pipeline = File.ReadAllText(Path.Combine(root, "Extensions", "PipelineExtensions.cs"));

        Assert.Contains("HttpContext.Connection.RemoteIpAddress", authController);
        Assert.DoesNotContain("X-Forwarded-For", authController);
        Assert.Contains("KnownProxies", network);
        Assert.Contains("TrustedProxies", network);
        Assert.Contains("UseForwardedHeaders", pipeline);
    }

    [Fact]
    public void SqlStoreLocksTheKeyBeforeReadingItsCounter()
    {
        var root = TestPaths.RepositoryRoot;
        var store = File.ReadAllText(Path.Combine(root, "src", "TaskRite.Api.Infrastructure", "Security", "RateLimiting", "SqlRateLimitCounterStore.cs"));

        Assert.Contains("BeginLockingTransactionAsync", store);
        Assert.Contains("transaction.LockAsync(\"TaskRite:RateLimit:\" + keyHash", store);
    }

    [Fact]
    public void DistributedCounterMigrationCreatesSharedTable()
    {
        var root = TestPaths.RepositoryRoot;
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0005_distributed_rate_limit_counters.sql"));

        Assert.Contains("Distributed_Rate_Limit_Counters", migration);
        Assert.Contains("PRIMARY KEY", migration);
        Assert.Contains("KeyHash", migration);
        Assert.DoesNotContain("Email", migration);
        Assert.DoesNotContain("ApiKey", migration);
    }

    [Fact]
    public void SensitivePublicFlowsUseDistributedPolicies()
    {
        var root = TestPaths.RepositoryRoot;
        var files = string.Join(Environment.NewLine, new[]
        {
            File.ReadAllText(Path.Combine(root, "src", "TaskRite.Api.Application", "Auth", "AuthService.cs")),
            File.ReadAllText(Path.Combine(root, "src", "TaskRite.Api.Application", "Admin", "SystemAdminAuthService.cs")),
            File.ReadAllText(Path.Combine(root, "src", "TaskRite.Api.Application", "ForgotPassword", "ForgotPasswordService.cs")),
            File.ReadAllText(Path.Combine(root, "Controllers", "CustomerTicketPortalController.cs"))
        });

        Assert.Contains("RateLimitPolicyNames.AuthLogin", files);
        Assert.Contains("RateLimitPolicyNames.AuthLoginOtp", files);
        Assert.Contains("RateLimitPolicyNames.AdminLoginIdentifier", files);
        Assert.Contains("RateLimitPolicyNames.ForgotPasswordSendCode", files);
        Assert.Contains("RateLimitPolicyNames.CustomerPortalSession", files);
    }

    private static DistributedRateLimiter CreateLimiter(
        IRateLimitCounterStore store,
        IRateLimitClock? clock = null,
        DistributedRateLimitOptions? options = null)
        => new(
            store,
            clock ?? new FakeClock(DateTimeOffset.UtcNow),
            new FakeOptionsMonitor<DistributedRateLimitOptions>(options ?? new DistributedRateLimitOptions()),
            NullLogger<DistributedRateLimiter>.Instance);

    private static RateLimitDimension[] Dimensions(string identifier, string ip)
        => new[]
        {
            new RateLimitDimension("identifier", identifier),
            new RateLimitDimension("ip", ip)
        };

    private static class TestPaths
    {
        public static string RepositoryRoot { get; } = LocateRepositoryRoot();

        private static string LocateRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.csproj")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate TaskRite.Api repository root.");
        }
    }

    private sealed class InMemoryRateLimitCounterStore : IRateLimitCounterStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, RateLimitCounterSnapshot> _counters = new(StringComparer.Ordinal);

        public Task<RateLimitCounterSnapshot?> GetAsync(string keyHash, DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_counters.TryGetValue(keyHash, out var snapshot) || snapshot.ExpiresAt <= now)
                {
                    return Task.FromResult<RateLimitCounterSnapshot?>(null);
                }

                return Task.FromResult<RateLimitCounterSnapshot?>(snapshot);
            }
        }

        public Task<RateLimitCounterSnapshot> IncrementAsync(string keyHash, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_counters.TryGetValue(keyHash, out var snapshot) || snapshot.ExpiresAt <= now)
                {
                    snapshot = new RateLimitCounterSnapshot(1, now.Add(window));
                }
                else
                {
                    snapshot = snapshot with { Count = snapshot.Count + 1 };
                }

                _counters[keyHash] = snapshot;
                return Task.FromResult(snapshot);
            }
        }

        public Task ClearAsync(string keyHash, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _counters.Remove(keyHash);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingRateLimitCounterStore : IRateLimitCounterStore
    {
        public Task<RateLimitCounterSnapshot?> GetAsync(string keyHash, DateTimeOffset now, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("store unavailable");

        public Task<RateLimitCounterSnapshot> IncrementAsync(string keyHash, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("store unavailable");

        public Task ClearAsync(string keyHash, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("store unavailable");
    }

    private sealed class FakeClock : IRateLimitClock
    {
        public FakeClock(DateTimeOffset utcNow)
        {
            UtcNow = utcNow;
        }

        public DateTimeOffset UtcNow { get; set; }
    }

    private sealed class FakeOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public FakeOptionsMonitor(T value)
        {
            CurrentValue = value;
        }

        public T CurrentValue { get; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
