using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Security.RateLimiting;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class LoginBudgetSqlTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    private sealed class StorageFailureLog : ILogger<DistributedRateLimiter>
    {
        public readonly ConcurrentQueue<string> Failures = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter)
        {
            if (error is not null)
                Failures.Enqueue(error is SqlException sql ? "SQL_" + sql.Number : error.GetType().Name);
        }
    }

    private sealed class Clock : IRateLimitClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    private sealed class Monitor : IOptionsMonitor<DistributedRateLimitOptions>
    {
        public DistributedRateLimitOptions CurrentValue { get; } = new();
        public DistributedRateLimitOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<DistributedRateLimitOptions, string?> listener) => null;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Distributed_atomic_reservations_bound_rotating_IP_or_identifier(bool rotateIp)
    {
        // Reproduce key-range contention across independent fresh counter sets.
        for (var iteration = 0; iteration < 3; iteration++)
        {
            var clock = new Clock();
            var monitor = new Monitor();
            var prefix = "login-budget-" + Guid.NewGuid().ToString("N");
            var failures = new StorageFailureLog();
            var limiters = Enumerable.Range(0, 2)
                .Select(_ => new DistributedRateLimiter(new SqlRateLimitCounterStore(sql.Configuration), clock, monitor, failures))
                .ToArray();
            var policy = "test.login-budget." + prefix;
            var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => AuthAttemptBudget.ConsumeAsync(limiters[i % 2], policy,
                new[]
                {
                    new RateLimitDimension("identifier", rotateIp ? prefix : prefix + i),
                    new RateLimitDimension("ip", rotateIp ? prefix + i : prefix)
                },
                5,
                TimeSpan.FromMinutes(10),
                default)));
            Assert.True(failures.Failures.IsEmpty, "Rate-limit SQL error codes: " + string.Join(",", failures.Failures));
            Assert.DoesNotContain(results, x => x.StoreUnavailable);
            Assert.Equal(rotateIp ? 5 : 30, results.Count(x => x.IsAllowed));
            clock.UtcNow = clock.UtcNow.AddMinutes(11);
            Assert.True(
                (await AuthAttemptBudget.ConsumeAsync(
                    limiters[0],
                    policy,
                    new[] { new RateLimitDimension("identifier", prefix), new RateLimitDimension("ip", prefix) },
                    5,
                    TimeSpan.FromMinutes(10),
                    default)).IsAllowed);
        }
    }
}
