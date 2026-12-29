using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.SupportOperations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportOperationsWorkerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupportOperationsDisabledDoesNoWorkAndEnabledFailureIsNotHealthy(bool enabled)
    {
        var scopes = new DeniedScopes();
        var registry = new WorkerReadinessRegistry();
        using var worker = new SupportOperationsWorker(
            scopes,
            Config(new() { ["SupportOperations:Enabled"] = enabled.ToString() }),
            NullLogger<SupportOperationsWorker>.Instance,
            registry);
        await worker.StartAsync(default);
        if (enabled)
        {
            await Until(() => registry.Status("SupportOperationsWorker") == "failed");
            Assert.Equal(1, scopes.Calls);
        }
        else
        {
            await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, scopes.Calls);
            Assert.Equal("unobserved", registry.Status("SupportOperationsWorker"));
        }
        await worker.StopAsync(default);
    }

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static async Task Until(Func<bool> predicate)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!predicate())
            await Task.Delay(10, limit.Token);
    }

    private sealed class DeniedScopes : IServiceScopeFactory
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);

        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("Synthetic scope failure; no SQL or provider connection.");
        }
    }
}
