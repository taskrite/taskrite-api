using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.UserProfiles;
using TaskRite.Api.Application.UserProfiles.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Identity;
using Xunit;

namespace TaskRite.Api.Tests;

// Real production JWT registration, routing, controller, identity and service;
// session/membership/repository are explicit in-memory substitutes, not SQL proof.
public sealed class JwtProfileHttpTests
{
    [Fact]
    public async Task Signed_stale_product_claims_cannot_bypass_current_membership_or_revoked_session()
    {
        var key = RandomNumberGenerator.GetBytes(64);
        var state = new State();
        var repo = new Repository();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = Convert.ToBase64String(key),
            ["Jwt:Issuer"] = "taskrite-tests",
            ["Jwt:Audience"] = "taskrite-test-client"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddTaskRiteAuthentication(builder.Configuration);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
        builder.Services.AddSingleton<IProductAccessService>(state);
        builder.Services.AddSingleton<IAuthSessionValidator>(state);
        builder.Services.AddSingleton<IUserProfileRepository>(repo);
        builder.Services.AddScoped<IUserProfileService, UserProfileService>();
        builder.Services.AddTaskRiteControllers().AddApplicationPart(typeof(TasksController).Assembly);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = new Uri(address) };
            string Token(int user, string role = "user", int minutes = 10, string issuer = "taskrite-tests") => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer,
                "taskrite-test-client",
                [new Claim(ClaimTypes.NameIdentifier, user.ToString()), new Claim(ClaimTypes.Role, role), new Claim("sid", "synthetic-session"), new Claim("products", "[1,2]")],
                expires: DateTime.UtcNow.AddMinutes(minutes),
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Convert.ToBase64String(key))), SecurityAlgorithms.HmacSha256)));
            async Task Check(string name, string token, HttpMethod method, int product, int expected)
            {
                var before = repo.Calls;
                using var request = new HttpRequestMessage(
                    method,
                    "/api/UserProfiles" + (method == HttpMethod.Delete ? "/avatar" : method == HttpMethod.Post ? "/avatar-base64" : "") + "?productId=" + product);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (method == HttpMethod.Post)
                    request.Content = new StringContent("{\"fileName\":\"private.png\",\"mimeType\":\"image/png\",\"base64Data\":\"AA==\"}", Encoding.UTF8, "application/json");
                if (method == HttpMethod.Put)
                    request.Content = new StringContent("{\"name\":\"Synthetic\",\"surName\":\"Profile\"}", Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request);
                var content = await response.Content.ReadAsStringAsync();
                Assert.Equal(expected, (int)response.StatusCode);
                if (expected != 200)
                {
                    Assert.Equal(before, repo.Calls);
                    Assert.DoesNotContain("PROFILE_CANARY", content);
                }
                else
                    Assert.True(repo.Calls > before);
            }
            // A, B, AB, None, A administrator and restricted A member. Product
            // role is not inferred from a JWT global role; profile is own-user data.
            foreach (var (user, product) in new[] { (11, 1), (12, 2), (13, 1), (13, 2), (15, 1), (16, 1) })
                state.Members.Add((user, product));
            foreach (var (user, foreign) in new[] { (11, 2), (12, 1), (14, 1), (15, 2), (16, 2) })
                foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Post })
                    await Check("foreign-or-none", Token(user), method, foreign, 403);
            foreach (var user in new[] { 11, 13, 15, 16 })
                await Check("authorized-own-profile", Token(user), HttpMethod.Get, 1, 200);
            var old = Token(13);
            await Check("AB-before-revoke", old, HttpMethod.Get, 2, 200);
            state.Members.Remove((13, 2));
            await Check("old-token-B-after-revoke", old, HttpMethod.Get, 2, 403);
            await Check("old-token-A-preserved", old, HttpMethod.Get, 1, 200);
            await Check("new-token-cannot-restore-B", Token(13), HttpMethod.Put, 2, 403);
            state.RevokedUsers.Add(13);
            await Check("session-revoked", old, HttpMethod.Get, 1, 401);
            await Check("system-admin-numeric-collision", Token(11, "system_admin"), HttpMethod.Get, 1, 403);
            await Check("expired-token", Token(11, minutes: -1), HttpMethod.Get, 1, 401);
            await Check("wrong-issuer", Token(11, issuer: "foreign-test-issuer"), HttpMethod.Get, 1, 401);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed class State : IProductAccessService, IAuthSessionValidator
    {
        public HashSet<(int User, int Product)> Members { get; } = [];
        public HashSet<int> RevokedUsers { get; } = [];
        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken ct = default) => Task.FromResult(Members.Contains((userId, productId)));

        public Task RevokeAsync(ClaimsPrincipal principal, CancellationToken ct = default)
        {
            RevokedUsers.Add(int.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!));
            return Task.CompletedTask;
        }

        public Task<bool> IsActiveAsync(ClaimsPrincipal? principal, CancellationToken ct = default)
            => Task.FromResult(!RevokedUsers.Contains(int.Parse(principal!.FindFirstValue(ClaimTypes.NameIdentifier)!)));
    }

    private sealed class Repository : IUserProfileRepository
    {
        public int Calls;

        public Task<UserProfileDto> GetProfileAsync(int p, int u, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new UserProfileDto { Name = "PROFILE_CANARY" });
        }

        public Task<bool> UpdateProfileAsync(int u, UpdateUserProfileRequest r, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(true);
        }

        public Task<string> SaveAvatarAsync(int u, string name, byte[] bytes, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult("/synthetic-avatar");
        }

        public Task DeleteAvatarAsync(int u, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }
}
