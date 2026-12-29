using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Admin;
using TaskRite.Api.Application.Admin.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RefreshCookieOriginTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "same-site", true)]
    [InlineData(null, "cross-site", false)]
    [InlineData("https://api.taskrite.test", "cross-site", true)]
    [InlineData("https://api.taskrite.test:8443", null, false)]
    [InlineData("http://api.taskrite.test", null, false)]
    [InlineData("https://APP.taskrite.test/", null, true)]
    [InlineData("https://evil.test", null, false)]
    [InlineData("null", null, false)]
    [InlineData("http://localhost:3000", null, false)]
    public async Task Logout_accepts_only_the_own_and_the_configured_origins(string? origin, string? fetchSite, bool allowed)
    {
        var calls = 0;
        var service = RemediationProxy.Stub<ISystemAdminAuthService>((_, _) =>
        {
            calls++;
            return Task.FromResult(OperationResult<bool>.Success(true));
        });
        var environment = RemediationProxy.Stub<IWebHostEnvironment>((_, _) => "Production");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["App:Url"] = "https://app.taskrite.test/" }).Build();
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("api.taskrite.test");
        if (origin != null)
            http.Request.Headers.Origin = origin;
        if (fetchSite != null)
            http.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        var controller = new AdminAuthController(service, environment, configuration) { ControllerContext = new ControllerContext { HttpContext = http } };

        var result = await controller.Logout(new SystemAdminRefreshRequest { RefreshToken = "synthetic" }, default);

        Assert.Equal(allowed ? 1 : 0, calls);
        if (allowed)
        {
            Assert.IsType<OkObjectResult>(result);
            var cookie = http.Response.Headers.SetCookie.ToString();
            Assert.Contains("path=/api/admin/auth", cookie);
            Assert.Contains("secure", cookie);
        }
        else
        {
            Assert.Equal(403, Assert.IsType<ObjectResult>(result).StatusCode);
            Assert.Equal(0, http.Response.Headers.SetCookie.Count);
        }
    }
}
