using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using TaskRite.Api.Extensions;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportInboxReadinessTests
{
    [Fact]
    public void RetryAfterIsExposedWithoutBroadeningAllowedOriginsOrCredentials()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { { "Cors:AllowedOrigins:0", "https://frontend.example.invalid" } }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTaskRiteCorsPolicy(config, new Environment());
        using var provider = services.BuildServiceProvider();
        var policy = provider.GetRequiredService<IOptions<CorsOptions>>().Value.GetPolicy("AllowFrontend")!;
        Assert.Contains("Retry-After", policy.ExposedHeaders);
        Assert.Equal(new[] { "https://frontend.example.invalid" }, policy.Origins);
        Assert.True(policy.SupportsCredentials);
        Assert.DoesNotContain("*", policy.Origins);
    }

    private sealed class Environment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "OfflineFixture";
        public string WebRootPath { get; set; } = ".";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
