using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Licensing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SaasEntitlementFeatureGateTests
{
    [Fact]
    public void DefaultSaaSEntitlements_DenyFeaturesThatAreNotEnabled()
    {
        var service = CreateService(new Dictionary<string, string?>());

        var result = service.CheckFeature("Optional_Feature");

        Assert.False(result.IsAllowed);
        Assert.Equal("subscription_feature_missing:Optional_Feature", result.Reason);
        Assert.False(service.HasFeature("Optional_Feature"));
    }

    [Fact]
    public void DefaultSaaSEntitlements_KeepDefaultFeatures()
    {
        var service = CreateService(new Dictionary<string, string?>());

        Assert.True(service.CheckFeature("Customer_Ticket").IsAllowed);
    }

    [Fact]
    public void ConfiguredSaaSEntitlements_CanExplicitlyEnableAFeature()
    {
        var service = CreateService(new Dictionary<string, string?>
        {
            ["SaaS:EnabledFeatures:0"] = "Optional_Feature"
        });

        Assert.True(service.CheckFeature("Optional_Feature").IsAllowed);
        Assert.True(service.HasFeature("Optional_Feature"));
    }

    private static SaasEntitlementService CreateService(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        return new SaasEntitlementService(configuration);
    }
}
