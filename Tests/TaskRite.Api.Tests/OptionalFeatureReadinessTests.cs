using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaskRite.Api.HealthChecks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class OptionalFeatureReadinessTests
{
    [Fact]
    public async Task Without_optional_features_no_database_is_needed()
        => Assert.Equal(HealthStatus.Healthy, (await CheckAsync([])).Status);

    [Theory]
    [InlineData("Tasks:BranchReconciliation:Enabled", "true", "task-branch-recovery-requires-cas")]
    [InlineData("Tasks:GlobalConcurrency:Enabled", "true", "task-global-concurrency-unavailable")]
    [InlineData("Chat:DurableMessages:Enabled", "unknown", "chat-durable-configuration-invalid")]
    [InlineData("Chat:DurableMessages:Enabled", "true", "chat-durable-schema-unavailable")]
    public async Task A_feature_that_cannot_work_is_reported(string setting, string value, string problem)
    {
        var result = await CheckAsync(new() { [setting] = value });

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal(problem, result.Description);
    }

    private static Task<HealthCheckResult> CheckAsync(Dictionary<string, string?> settings)
        => new OptionalFeatureReadinessCheck(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).CheckHealthAsync(new());
}
