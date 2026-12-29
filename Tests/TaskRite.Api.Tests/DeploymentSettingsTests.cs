using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Licensing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DeploymentSettingsTests
{
    private static IConfiguration Config(string? mode) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Deployment:Mode"] = mode }).Build();

    [Theory]
    [InlineData(null, DeploymentMode.Enterprise)]
    [InlineData("", DeploymentMode.Enterprise)]
    [InlineData("enterprise", DeploymentMode.Enterprise)]
    [InlineData(" saas ", DeploymentMode.SaaS)]
    public void Known_modes_are_read(string? value, DeploymentMode expected) => Assert.Equal(expected, DeploymentSettings.Mode(Config(value)));

    [Theory]
    [InlineData("OnPrem")]
    [InlineData("1")]
    public void An_unknown_mode_is_refused(string value) => Assert.Throws<InvalidOperationException>(() => DeploymentSettings.Mode(Config(value)));

    [Fact]
    public void The_example_configuration_names_a_known_mode()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "TaskRite.Api.sln")))
            folder = folder.Parent;
        var example = new ConfigurationBuilder().AddJsonFile(Path.Combine(folder!.FullName, "config", "appsettings.example.json")).Build();
        Assert.Equal(DeploymentMode.Enterprise, DeploymentSettings.Mode(example));
    }
}
