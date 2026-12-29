using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Middleware;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SecurityHeadersMiddlewareTests
{
    private static async Task<IHeaderDictionary> Run(Action<HttpContext>? endpoint = null, string? frontend = "https://app.example.com/crm")
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["App:FrontendBaseUrl"] = frontend }).Build();
        var middleware = new SecurityHeadersMiddleware(context =>
        {
            endpoint?.Invoke(context);
            return Task.CompletedTask;
        }, configuration);
        var context = new DefaultHttpContext();
        await middleware.InvokeAsync(context);
        return context.Response.Headers;
    }

    [Fact]
    public async Task Every_response_gets_baseline_browser_hardening()
    {
        var headers = await Run();
        Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
        Assert.Equal("no-referrer", headers["Referrer-Policy"]);
        Assert.Equal("default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'self' https://app.example.com", headers["Content-Security-Policy"]);
        Assert.False(headers.ContainsKey("X-Frame-Options")); // frame-ancestors governs framing so the frontend can preview files.
    }

    [Fact]
    public async Task Endpoint_specific_values_win_over_defaults()
    {
        var headers = await Run(context => context.Response.Headers["Referrer-Policy"] = "strict-origin");
        Assert.Equal("strict-origin", headers["Referrer-Policy"]);
    }

    [Fact]
    public async Task Missing_frontend_configuration_only_allows_same_origin_framing()
    {
        var headers = await Run(frontend: null);
        Assert.EndsWith("frame-ancestors 'self'", headers["Content-Security-Policy"].ToString());
    }
}
