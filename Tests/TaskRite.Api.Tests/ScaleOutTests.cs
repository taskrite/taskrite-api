using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Common.Hosting;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ScaleOutTests
{
    private static IConfiguration Config(Dictionary<string, string?> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Single_instance_configuration_has_no_scale_out_requirements()
    {
        var configuration = Config(new() { ["Deployment:Mode"] = "SaaS", ["Storage:Provider"] = "Local" });
        Assert.Empty(ScaleOutPrerequisites.Problems(configuration));
        ScaleOutPrerequisites.Validate(configuration);
    }

    [Fact]
    public void Multi_instance_rejects_local_state_that_would_diverge()
    {
        var configuration = Config(new()
        {
            [ScaleOutPrerequisites.SettingName] = "true",
            ["Storage:Provider"] = "Local",
            ["Workers:Leadership:Enabled"] = "false"
        });
        var problems = ScaleOutPrerequisites.Problems(configuration);
        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, p => p.Contains("Realtime:Backplane"));
        Assert.Contains(problems, p => p.Contains("DataProtection:KeyRingPath"));
        Assert.Contains(problems, p => p.Contains("Storage:Provider"));
        Assert.Contains(problems, p => p.Contains("Workers:Leadership:Enabled"));
        Assert.Throws<InvalidOperationException>(() => ScaleOutPrerequisites.Validate(configuration));
    }

    [Fact]
    public void Multi_instance_accepts_shared_prerequisites()
    {
        var configuration = Config(new()
        {
            [ScaleOutPrerequisites.SettingName] = "true",
            ["Storage:Provider"] = "R2",
            ["DataProtection:KeyRingPath"] = "/shared/keys",
            ["Realtime:Backplane"] = "Redis"
        });
        Assert.Empty(ScaleOutPrerequisites.Problems(configuration));
        var withCalls = Config(new()
        {
            [ScaleOutPrerequisites.SettingName] = "true",
            ["Storage:Provider"] = "R2",
            ["DataProtection:KeyRingPath"] = "/k",
            ["Realtime:Backplane"] = "Redis",
            ["CLOUDFLARE_TURN_ENABLED"] = "true"
        });
        Assert.Contains(ScaleOutPrerequisites.Problems(withCalls), p => p.Contains("CLOUDFLARE_TURN_ENABLED"));
    }

    [Fact]
    public async Task Leadership_is_a_no_op_outside_saas_and_fails_closed_without_a_database()
    {
        await using var enterprise = new SqlWorkerLeadership(Config(new() { ["Deployment:Mode"] = "Enterprise" }), NullLogger<SqlWorkerLeadership>.Instance);
        Assert.True(await enterprise.IsLeaderAsync("Any", default));

        await using var saasWithoutDb = new SqlWorkerLeadership(Config(new() { ["Deployment:Mode"] = "SaaS" }), NullLogger<SqlWorkerLeadership>.Instance);
        Assert.False(await saasWithoutDb.IsLeaderAsync("Any", default));

        await using var multi = new SqlWorkerLeadership(Config(new() { [ScaleOutPrerequisites.SettingName] = "true" }), NullLogger<SqlWorkerLeadership>.Instance);
        Assert.False(await multi.IsLeaderAsync("Any", default));

        IWorkerLeadership? none = null;
        Assert.True(await none.IsLeaderOrSoleAsync("Any", default));
        Assert.Equal("TaskRite:Worker:Any:v1", SqlWorkerLeadership.ResourceFor("Any"));
    }

    [Fact]
    public async Task Follower_skips_the_tick_and_stays_ready()
    {
        var configuration = Config(new() { ["SprintAnalytics:Enabled"] = "true" });
        // The analytics service is not registered: a leader tick would fail (see SprintWorkerReadinessTests).
        using var services = new ServiceCollection().BuildServiceProvider();
        var readiness = new WorkerReadinessRegistry();
        using var worker = new SprintAnalyticsWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            configuration,
            NullLogger<SprintAnalyticsWorker>.Instance,
            readiness,
            new FixedLeadership(false));
        await worker.StartAsync(default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (readiness.Status(nameof(SprintAnalyticsWorker)) != "succeeded")
            await Task.Delay(10, timeout.Token);
        Assert.Equal("succeeded", readiness.Status(nameof(SprintAnalyticsWorker)));
        await worker.StopAsync(default);
    }

    [Fact]
    public void Due_date_claim_is_a_conditional_insert()
    {
        Assert.Contains("INSERT INTO dbo.TaskDueDateReminderLog", TaskDueDateReminderStore.ClaimSql(SqlDialect.SqlServer));
        Assert.Contains("WHERE NOT EXISTS", TaskDueDateReminderStore.ClaimSql(SqlDialect.SqlServer));
    }

    private sealed class FixedLeadership(bool leader) : IWorkerLeadership
    {
        public Task<bool> IsLeaderAsync(string worker, CancellationToken cancellationToken) => Task.FromResult(leader);
    }

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; } = value;
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class SharedCounterStore : IRateLimitCounterStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, RateLimitCounterSnapshot> _counters = new(StringComparer.Ordinal);

        public Task<RateLimitCounterSnapshot?> GetAsync(string keyHash, DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            lock (_gate)
                return Task.FromResult(_counters.TryGetValue(keyHash, out var s) && s.ExpiresAt > now ? s : null);
        }

        public Task<RateLimitCounterSnapshot> IncrementAsync(string keyHash, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                var next = _counters.TryGetValue(keyHash, out var s) && s.ExpiresAt > now ? s with { Count = s.Count + 1 } : new RateLimitCounterSnapshot(1, now.Add(window));
                _counters[keyHash] = next;
                return Task.FromResult(next);
            }
        }

        public Task ClearAsync(string keyHash, CancellationToken cancellationToken = default)
        {
            lock (_gate)
                _counters.Remove(keyHash);
            return Task.CompletedTask;
        }
    }
}
