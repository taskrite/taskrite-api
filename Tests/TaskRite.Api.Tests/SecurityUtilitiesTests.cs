using TaskRite.Api.Application.Security;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SecurityUtilitiesTests
{
    [Theory]
    [InlineData("http://localhost:3000")]
    [InlineData("https://127.0.0.1/internal")]
    [InlineData("ftp://example.com/file")]
    [InlineData("not-a-url")]
    public async Task OutboundUrlGuard_BlocksUnsafeTargets(string url)
    {
        var result = await OutboundUrlGuard.ValidateAsync(url, new OutboundEgressOptions(), new SystemOutboundDnsResolver());
        Assert.False(result.IsAllowed);
    }
}
