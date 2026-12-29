using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaskRite.Api.Extensions;
using Xunit;

namespace TaskRite.Api.Tests.Authorization;

public sealed class FallbackAuthorizationPolicyTests
{
    // Endpoints that forget [Authorize] must not become public. Public protocols opt out with [AllowAnonymous].
    [Fact]
    public void Endpoints_without_authorization_metadata_require_an_authenticated_normal_user()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
            ["Jwt:Issuer"] = "fallback-test",
            ["Jwt:Audience"] = "fallback-test"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTaskRiteAuthentication(configuration);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value;

        Assert.NotNull(options.FallbackPolicy);
        Assert.Contains(options.FallbackPolicy!.Requirements, r => r is DenyAnonymousAuthorizationRequirement);
        Assert.Same(options.DefaultPolicy, options.FallbackPolicy);
    }
}
