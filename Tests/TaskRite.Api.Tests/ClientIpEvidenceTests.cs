using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Audit;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ClientIpEvidenceTests
{
    [Theory]
    [InlineData("172.20.0.1", "172.20.0.1")]
    [InlineData("::ffff:172.20.0.1", "172.20.0.1")]
    [InlineData("::ffff:172.20.0.1", "::ffff:172.20.0.1")]
    public async Task Trusted_docker_proxy_records_forwarded_client_not_gateway(string peer, string trusted)
    {
        var context = await ForwardAsync(peer, trusted, "::ffff:203.0.113.9");
        Assert.Equal("203.0.113.9", Snapshot(context).IpAddress);
        Assert.Equal("Fixture Browser/1.0", Snapshot(context).UserAgent);
    }

    [Fact]
    public async Task Untrusted_client_cannot_forge_evidence_with_forwarded_or_vendor_headers()
    {
        var context = await ForwardAsync("198.51.100.7", "172.20.0.1", "203.0.113.9");
        Assert.Equal("198.51.100.7", Snapshot(context).IpAddress);
    }

    [Fact]
    public async Task Missing_forwarded_headers_does_not_invent_a_public_client_address()
    {
        var context = await ForwardAsync("::ffff:172.20.0.1", "172.20.0.1", null);
        Assert.Equal("172.20.0.1", Snapshot(context).IpAddress);
    }

    [Fact]
    public async Task Default_one_hop_uses_nearest_forwarded_address_instead_of_client_supplied_prefix()
    {
        var context = await ForwardAsync("172.20.0.1", "172.20.0.1", "198.51.100.99, 203.0.113.9");
        Assert.Equal("203.0.113.9", Snapshot(context).IpAddress);
    }

    [Fact]
    public void Native_ipv6_and_missing_context_are_preserved()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8::9");
        Assert.Equal("2001:db8::9", Snapshot(context).IpAddress);
        Assert.Null(new HttpAuditRequestContext(new HttpContextAccessor { HttpContext = null }).GetCurrent().IpAddress);
    }

    [Theory]
    [InlineData("::ffff:172.20.0.1", "192.0.2.66")]
    [InlineData("198.51.100.7", "198.51.100.7")]
    public async Task Direct_cloudflare_header_requires_configured_header_and_trusted_peer(string peer, string expected)
    {
        // CF-Connecting-IP remains a single value even if a caller prefixes X-Forwarded-For.
        var context = await ForwardAsync(peer, "172.20.0.1", "198.51.100.99, 203.0.113.9", "CF-Connecting-IP");
        Assert.Equal(expected, Snapshot(context).IpAddress);
    }

    private static async Task<HttpContext> ForwardAsync(string peer, string trusted, string? forwarded, string? forwardedForHeader = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ReverseProxy:TrustedProxies:0"] = trusted,
            ["ReverseProxy:ForwardedForHeaderName"] = forwardedForHeader,
        }).Build();
        var services = new ServiceCollection();
        services.AddTaskRiteForwardedHeaders(configuration);
        using var provider = services.BuildServiceProvider();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Headers.UserAgent = "Fixture Browser/1.0";
        context.Request.Headers["CF-Connecting-IP"] = "192.0.2.66";
        context.Request.Headers["X-Real-IP"] = "192.0.2.66";
        if (forwarded != null)
        {
            context.Request.Headers["X-Forwarded-For"] = forwarded;
            context.Request.Headers["X-Forwarded-Proto"] = string.Join(", ", Enumerable.Repeat("https", forwardedForHeader == null ? forwarded.Split(',').Length : 1));
        }
        var middleware = new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance,
            provider.GetRequiredService<IOptions<ForwardedHeadersOptions>>());
        await middleware.Invoke(context);
        return context;
    }

    private static AuditRequestContextSnapshot Snapshot(HttpContext context)
        => new HttpAuditRequestContext(new HttpContextAccessor { HttpContext = context }).GetCurrent();
}
