using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

// Owned loopback Kestrel only. Never starts Program, SQL, workers, SMTP or external HTTP.
public sealed class SupportTicketLinkAuthorizationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ticket_http_payload_filters_each_link_using_existing_object_policy(bool boardAllowed)
    {
        var queried = new List<int>();
        var work = RemediationProxy.Stub<IWorkItemAccessService>((name, args) => name switch
        {
            "GetSupportTicketProductIdAsync" => Task.FromResult<int?>(10),
            "CanAccessSupportTicketAsync" => Task.FromResult(true),
            "GetTaskProductIdAsync" => Task.FromResult<int?>((int)args[0]! switch
            {
                1 => 10,
                2 => 20,
                3 => null,
                4 => 10,
                _ => null
            }),
            "CanAccessTaskAsync" => Read((int)args[0]!),
            "GetReadableTaskIdsAsync" => Batch((IEnumerable<int>)args[2]!),
            _ => throw new InvalidOperationException(name)
        });
        async Task<IReadOnlySet<int>> Batch(IEnumerable<int> ids)
        {
            var allowed = new HashSet<int>();
            foreach (var id in ids.Where(id => id is 1 or 4))
                if (await Read(id))
                    allowed.Add(id);
            return allowed;
        }
        Task<bool> Read(int id)
        {
            queried.Add(id);
            return Task.FromResult(boardAllowed && id == 1);
        }
        var repo = RemediationProxy.Stub<ISupportTicketDetailRepository>((name, _) => name switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetTicketAsync" => Task.FromResult<SupportTicketDetailDto?>(new() { id = 99, title = "Visible ticket", createdAt = new(2026, 11, 5, 10, 0, 0), priority = "medium" }),
            "GetResponsesAsync" => Task.FromResult<IReadOnlyCollection<TicketResponseDto>>([new() { id = 50, content = "Visible reply" }]),
            "GetAttachmentsAsync" => Task.FromResult<IReadOnlyCollection<TicketAttachmentDto>>([]),
            "GetLinkedTasksAsync" => Task.FromResult<IReadOnlyCollection<LinkedTaskDto>>([
                new(){Id=1,Title="Allowed task",Assignee="Allowed assignee"},
                new(){Id=2,Title="Foreign workspace secret"},new(){Id=3,Title="Deleted task secret"},new(){Id=4,Title="Denied task secret"}]),
            "GetSlaPoliciesAsync" => Task.FromResult<IReadOnlyDictionary<string, SupportTicketSlaPolicy>>(new Dictionary<string, SupportTicketSlaPolicy>()),
            _ => throw new InvalidOperationException(name)
        });
        var current = RemediationProxy.Stub<ICurrentUserService>((name, _) => name switch
{
    "get_IsAuthenticated" => true,
    "get_UserId" => 7,
    _ => throw new InvalidOperationException(name)
});
        var product = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true));
        var detail = new SupportTicketDetailService(current, product, repo, work);
        await WithServer(detail, work, async client =>
        {
            client.DefaultRequestHeaders.Add("X-Fixture-Role", boardAllowed ? "developer" : "other");
            var response = await client.GetAsync("api/products/10/tickets/99");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            Assert.Equal("Visible ticket", doc.RootElement.GetProperty("ticket").GetProperty("title").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("responses").GetArrayLength());
            Assert.Equal(boardAllowed ? 1 : 0, doc.RootElement.GetProperty("linkedTasks").GetArrayLength());
            foreach (var secret in new[] { "Foreign workspace secret", "Deleted task secret", "Denied task secret" })
                Assert.DoesNotContain(secret, json);
            if (!boardAllowed)
            {
                Assert.DoesNotContain("Allowed task", json);
                Assert.DoesNotContain("Allowed assignee", json);
            }
        });
        Assert.Equal(new[] { 1, 4 }, queried); // Foreign/deleted IDs never enter the read check.
    }

    private static async Task WithServer(ISupportTicketDetailService? detail, IWorkItemAccessService? work, Func<HttpClient, Task> run)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuth>("Fixture", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(SupportTicketsController).Assembly).AddControllersAsServices();
        builder.Services.AddTransient<SupportTicketsController>(_ => new(null!, detail!, null!, null!, null!, null!, null!, null!, null!, null!, work!));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
            await run(client);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed class FixtureAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Fixture-Role"].ToString();
            if (role.Length == 0)
                return Task.FromResult(AuthenticateResult.NoResult());
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "7"), new Claim(ClaimTypes.Role, role)], Scheme.Name)), Scheme.Name)));
        }
    }
}
