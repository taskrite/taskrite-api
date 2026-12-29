using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;

namespace TaskRite.Api.Tests;

// A SameSite=None cookie without Secure is dropped by browsers, which logged users out on every
// reload whenever the API saw plain HTTP. None is only used together with Secure.
public sealed class RefreshCookieSameSiteTests
{
    private static async Task<string> RefreshCookie(string environment, string scheme, string apiHost, string origin)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Cors:AllowedOrigins:0"] = origin,
        }).Build();
        var service = Proxy<IAuthService>.Make((name, _) => name == nameof(IAuthService.RefreshTokenAsync)
            ? Task.FromResult(OperationResult<AuthTokenResponse>.Success(new AuthTokenResponse { AccessToken = "synthetic-access", RefreshToken = "synthetic-refresh" }))
            : throw new NotSupportedException(name));
        var http = new DefaultHttpContext();
        http.Request.Scheme = scheme;
        http.Request.Host = new HostString(apiHost);
        http.Request.Headers.Origin = origin;
        var controller = new AuthController(service,
            Proxy<IDistributedRateLimiter>.Make((name, _) => throw new NotSupportedException(name)),
            Proxy<IWebHostEnvironment>.Make((_, _) => environment), config, new TaskRiteMetrics(), NullLogger<AuthController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = http } };
        Assert.IsType<OkObjectResult>(await controller.RefreshToken(new RefreshTokenRequest(), default));
        return http.Response.Headers.SetCookie.ToString().ToLowerInvariant();
    }

    [Fact]
    public async Task PlainHttpDevelopmentUsesLaxSoTheCookieSurvivesReload()
    {
        var cookie = await RefreshCookie("Development", "http", "127.0.0.1:5080", "http://127.0.0.1:3000");
        Assert.Contains("samesite=lax", cookie);
        Assert.DoesNotContain("samesite=none", cookie);
        Assert.Contains("httponly", cookie);
    }

    [Fact]
    public async Task HttpsProductionCrossOriginKeepsNoneAndSecure()
    {
        var cookie = await RefreshCookie("Production", "https", "api.taskrite.test", "https://app.taskrite.test");
        Assert.Contains("samesite=none", cookie);
        Assert.Contains("secure", cookie);
    }

    [Fact]
    public async Task ProductionBehindPlainHttpProxyIsStillSecure()
    {
        var cookie = await RefreshCookie("Production", "http", "api.taskrite.test", "https://app.taskrite.test");
        Assert.Contains("secure", cookie);
        Assert.Contains("samesite=none", cookie);
    }

    public class Proxy<T> : DispatchProxy where T : class
    {
        private Func<string, object?[]?, object?> _call = null!;

        public static T Make(Func<string, object?[]?, object?> call)
        {
            var p = Create<T, Proxy<T>>();
            ((Proxy<T>)(object)p)._call = call;
            return p;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _call(targetMethod!.Name, args);
    }
}
