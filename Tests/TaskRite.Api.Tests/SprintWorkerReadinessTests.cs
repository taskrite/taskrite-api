using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SprintWorkerReadinessTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enabled_outbox_cycle_failure_is_observed_and_disabled_worker_does_no_work(bool enabled)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SprintAnalytics:OutboxEnabled"] = enabled.ToString() }).Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var readiness = new WorkerReadinessRegistry();
        using var worker = new SprintEventOutboxWorker(services.GetRequiredService<IServiceScopeFactory>(), configuration, NullLogger<SprintEventOutboxWorker>.Instance, readiness);
        await worker.StartAsync(default);
        if (enabled)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (readiness.Status(nameof(SprintEventOutboxWorker)) != "failed")
                await Task.Delay(10, timeout.Token);
            Assert.Equal("failed", readiness.Status(nameof(SprintEventOutboxWorker)));
        }
        else
            Assert.Equal("unobserved", readiness.Status(nameof(SprintEventOutboxWorker)));
        await worker.StopAsync(default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analytics_missing_runtime_dependency_cannot_report_a_successful_cycle(bool enabled)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SprintAnalytics:Enabled"] = enabled.ToString() }).Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var readiness = new WorkerReadinessRegistry();
        using var worker = new SprintAnalyticsWorker(services.GetRequiredService<IServiceScopeFactory>(), configuration, NullLogger<SprintAnalyticsWorker>.Instance, readiness);
        await worker.StartAsync(default);
        if (enabled)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (readiness.Status(nameof(SprintAnalyticsWorker)) != "failed")
                await Task.Delay(10, timeout.Token);
            Assert.Equal("failed", readiness.Status(nameof(SprintAnalyticsWorker)));
        }
        else
            Assert.Equal("unobserved", readiness.Status(nameof(SprintAnalyticsWorker)));
        await worker.StopAsync(default);
    }
}
