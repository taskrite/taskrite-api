using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RouteAuthorizationTests
{
    [Fact]
    public async Task Production_route_catalog_and_every_JWT_protected_route_reject_anonymous_before_activation()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
            ["Jwt:Issuer"] = "taskrite-tests",
            ["Jwt:Audience"] = "taskrite-tests"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddTaskRiteAuthentication(builder.Configuration);
        builder.Services.AddAuthorization();
        builder.Services.AddTaskRiteControllers().AddApplicationPart(typeof(TasksController).Assembly);
        builder.Services.AddSignalR();
        builder.Services.AddHealthChecks();
        // No application services, SQL connection strings, workers or production
        // startup are registered. An authorization bypass cannot invoke a repository.
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTaskRiteEndpoints();
        await app.StartAsync();
        try
        {
            var catalog = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
                .Select(e => new CatalogEndpoint(e.RoutePattern.RawText ?? "", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.ToArray() ?? ["*"],
                    e.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.FullName ?? "",
                    e.Metadata.GetMetadata<ControllerActionDescriptor>()?.ActionName ?? e.DisplayName ?? "",
                    e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => new { a.Policy, a.Roles, a.AuthenticationSchemes }).ToArray(),
                    e.Metadata.GetMetadata<IAllowAnonymous>() is not null,
                    Sample(e.RoutePattern),
                    e.Metadata.GetOrderedMetadata<ConsumesAttribute>().SelectMany(c => c.ContentTypes).ToArray(),
                    e.Metadata.GetMetadata<ControllerActionDescriptor>()?.FilterDescriptors
                        .Select(f => f.Filter)
                        .OfType<AuthorizeFilter>()
                        .SelectMany(f => f.AuthorizeData ?? [])
                        .Select(a => a.Policy ?? "")
                        .ToArray()
                        ?? []))
                .OrderBy(e => e.Path, StringComparer.Ordinal).ThenBy(e => string.Join(",", e.Verbs)).ToArray();
            Assert.NotEmpty(catalog);
            Assert.DoesNotContain(catalog, e => e.Controller.Contains(".Infrastructure.", StringComparison.Ordinal));
            Assert.Contains(catalog, e => e.Path == "/health/live");
            Assert.Contains(catalog, e => e.Path.Contains("generalHub", StringComparison.Ordinal));
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            {
                BaseAddress = new Uri(address),
                Timeout = TimeSpan.FromSeconds(10)
            };
            var checkedRoutes = 0;
            var failures = new List<string>();
            failures.AddRange(EndpointReviewGate.Validate(JsonSerializer.Serialize(catalog), EndpointReviewGate.Manifest()));
            foreach (var endpoint in catalog.Where(e => e.Authorization.Length > 0 && !e.AllowAnonymous))
                foreach (var verb in endpoint.Verbs.Select(v => v == "*" ? "GET" : v))
                {
                    using var request = new HttpRequestMessage(new HttpMethod(verb), endpoint.SamplePath);
                    if (endpoint.Consumes.Contains("multipart/form-data"))
                        request.Content = new MultipartFormDataContent();
                    else if (verb is "POST" or "PUT" or "PATCH")
                        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                    using var response = await client.SendAsync(request);
                    var content = await response.Content.ReadAsByteArrayAsync();
                    checkedRoutes++;
                    if (response.StatusCode != HttpStatusCode.Unauthorized || content.Length != 0)
                        failures.Add($"{verb} {endpoint.Path}: {(int)response.StatusCode}, bytes={content.Length}");
                }
            Assert.Empty(failures);
            Assert.NotEqual(0, checkedRoutes);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static string Sample(RoutePattern pattern) => "/" + string.Join("/", pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
    {
        RoutePatternLiteralPart literal => literal.Content,
        RoutePatternSeparatorPart separator => separator.Content,
        RoutePatternParameterPart parameter => parameter.ParameterPolicies.Any(p => p.Content == "guid")
            ? "11111111-1111-1111-1111-111111111111"
            : parameter.ParameterPolicies.Any(p => p.Content is "int" or "long") ? "1" : "fixture",
        _ => throw new InvalidOperationException("Unsupported route part")
    }))));

    private sealed record CatalogEndpoint(
        string Path,
        string[] Verbs,
        string Controller,
        string Handler,
        object[] Authorization,
        bool AllowAnonymous,
        string SamplePath,
        string[] Consumes,
        string[] MvcAuthorizationFilters);

    private sealed class AnonymousAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
