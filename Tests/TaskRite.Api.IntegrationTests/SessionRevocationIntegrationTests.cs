using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.ForgotPassword;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
[Trait("Category", "Auth")]
public sealed class SessionRevocationIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private static string NewBearer() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    private static string Stored(IConfiguration config, string raw)
        => new RefreshTokenFingerprintPolicy(config).ForWrite(raw);

    private readonly SqlServerIntegrationFixture _sql;
    public SessionRevocationIntegrationTests(SqlServerIntegrationFixture sql) => _sql = sql;

    [Fact]
    public async Task Administrator_access_uses_separate_refresh_store_and_logout_binding()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        await using var c = await _sql.OpenConnectionAsync();
        var name = "test_admin_" + Guid.NewGuid().ToString("N");
        var id = await c.ExecuteScalarAsync<int>("""
            INSERT dbo.System_Admin_Users(Username,Email,DisplayName,PasswordHash)
            VALUES(@name,@email,'Fixture','synthetic');
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { name, email = name + "@fixture.invalid" });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()))).ToLowerInvariant();
        try
        {
            await c.ExecuteAsync("""
                INSERT dbo.System_Admin_RefreshTokens(AdminUserId,TokenHash,ExpiresAtUtc)
                VALUES(@id,@hash,DATEADD(day,1,SYSUTCDATETIME()))
                """, new { id, hash });
            using var http = host.Http(new JwtTokenService(host.Configuration).GenerateAccessToken(
                id,
                name,
                "system_admin",
                Guid.Parse(hash[..32])));
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/session-private")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsync("/session-logout", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/session-private")).StatusCode);
        }
        finally
        {
            await c.ExecuteAsync(
                "DELETE dbo.System_Admin_RefreshTokens WHERE AdminUserId=@id; DELETE dbo.System_Admin_Users WHERE Id=@id",
                new { id });
        }
    }

    [Fact]
    public async Task Http_logout_revokes_three_tabs_and_old_JWT_but_preserves_another_device()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        var first = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var other = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        using var http = host.Http(first.Access);
        using var second = host.Http(other.Access);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/session-private")).StatusCode);
        var tabs = new List<WireClient>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var tab = await host.ConnectTokenAsync(first.Access);
                tabs.Add(tab);
                await tab.InvokeAsync("JoinProductGroup", d.ProductAId);
            }
            await using var valid = await host.ConnectTokenAsync(other.Access);
            await valid.InvokeAsync("JoinProductGroup", d.ProductAId);
            Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsync("/session-logout", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/session-private")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/session-private")).StatusCode);
            var marker = Guid.NewGuid().ToString("N");
            await host.Hub.Clients.All.SendAsync("SessionProbe", new { marker });
            foreach (var tab in tabs)
            {
                await tab.WaitForClosedAsync();
                Assert.False(tab.Has("SessionProbe", marker));
                await Assert.ThrowsAnyAsync<Exception>(() => tab.InvokeAsync("JoinProductGroup", d.ProductAId));
            }
            await valid.WaitForAsync("SessionProbe", marker);
            await valid.InvokeAsync("JoinProductGroup", d.ProductAId);
            var groupMarker = Guid.NewGuid().ToString("N");
            await host.Hub.Clients
                .Group(SignalRGroupNames.Product(d.ProductAId))
                .SendAsync("SessionGroupProbe", new { marker = groupMarker });
            await valid.WaitForAsync("SessionGroupProbe", groupMarker);
            foreach (var tab in tabs)
                Assert.False(tab.Has("SessionGroupProbe", groupMarker));
            await Assert.ThrowsAnyAsync<Exception>(() => host.ConnectTokenAsync(first.Access));
            Assert.Null(
                (await new AuthRepository(host.Configuration).RotateRefreshTokenAsync(
                    Stored(host.Configuration, first.Refresh),
                    Stored(host.Configuration, NewBearer()),
                    DateTime.Now.AddDays(7),
                    "fixture")).User);
        }
        finally
        {
            foreach (var tab in tabs)
                await tab.DisposeAsync();
        }
    }

    [Fact]
    public async Task Password_reset_atomically_revokes_old_access_refresh_and_reset_replay()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        var first = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var second = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        await using var c = await _sql.OpenConnectionAsync();
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@id", new { id = d.MemberAUserId });
        var token = Guid.NewGuid().ToString("N");
        var recoveryConfig = new ConfigurationBuilder()
            .AddConfiguration(host.Configuration)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:RecoverySecrets:ActiveKeyId"] = "synthetic",
                ["Auth:RecoverySecrets:Keys:synthetic"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
                "Synthetic recovery key, never production")))
            }).Build();
        var recovery = new ForgotPasswordRepository(recoveryConfig);
        await recovery.CreateCodeAsync(d.MemberAUserId, email!, "482713", DateTime.Now.AddMinutes(5));
        Assert.Equal(d.MemberAUserId, await recovery.VerifyCodeAsync(email!, "482713", token, DateTime.Now.AddMinutes(15)));
        try
        {
            var repo = recovery;
            Assert.Null(await repo.CompletePasswordResetAsync(email!, token, "synthetic-new-password-hash"));
            Assert.NotNull(await repo.CompletePasswordResetAsync(email!, token, "must-not-apply"));
            foreach (var session in new[] { first, second })
            {
                using var http = host.Http(session.Access);
                Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/session-private")).StatusCode);
                Assert.Null(
                    (await new AuthRepository(host.Configuration).RotateRefreshTokenAsync(
                        Stored(host.Configuration, session.Refresh),
                        Stored(host.Configuration, NewBearer()),
                        DateTime.Now.AddDays(7),
                        "fixture")).User);
            }
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Password_Reset_Tokens WHERE User_ID=@id", new { id = d.MemberAUserId });
        }
    }

    [Theory]
    [InlineData("Is_Active=0")]
    [InlineData("Mail='changed@fixture.invalid'")]
    [InlineData("Role_ID=2")]
    public async Task Critical_user_change_invalidates_existing_session_even_after_reactivation(string change)
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        var session = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        await using var c = await _sql.OpenConnectionAsync();
        await c.ExecuteAsync($"UPDATE dbo.Users SET {change} WHERE ID=@id", new { id = d.MemberAUserId });
        await c.ExecuteAsync("UPDATE dbo.Users SET Is_Active=1 WHERE ID=@id", new { id = d.MemberAUserId });
        using var http = host.Http(session.Access);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/session-private")).StatusCode);
        Assert.Null(
            (await new AuthRepository(host.Configuration).RotateRefreshTokenAsync(
                Stored(host.Configuration, session.Refresh),
                Stored(host.Configuration, NewBearer()),
                DateTime.Now.AddDays(7),
                "fixture")).User);
    }

    [Fact]
    public async Task Concurrent_refresh_has_one_rotation_and_replay_invalidates_only_its_family()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        var session = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var repo = new AuthRepository(host.Configuration);
        var independent = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var rotations = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            var next = NewBearer();
            return (Result: await repo.RotateRefreshTokenAsync(
                Stored(host.Configuration, session.Refresh),
                Stored(host.Configuration, next),
                DateTime.Now.AddDays(7),
                "fixture"), Next: next);
        }));
        var winner = Assert.Single(rotations.Where(x => x.Result.Revoked));
        Assert.Equal(session.Session, winner.Result.User!.AuthSessionId);
        using var renewed = host.Http(new JwtTokenService(host.Configuration).GenerateAccessToken(
            d.MemberAUserId,
            d.MemberAUsername,
            "user",
            winner.Result.User.AuthSessionId));
        Assert.Equal(HttpStatusCode.Unauthorized, (await renewed.GetAsync("/session-private")).StatusCode);
        Assert.Null(
            (await repo.RotateRefreshTokenAsync(
                Stored(host.Configuration, session.Refresh),
                Stored(host.Configuration, NewBearer()),
                DateTime.Now.AddDays(7),
                "fixture")).User);
        using var http = host.Http(session.Access);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/session-private")).StatusCode);
        Assert.Null(
            (await repo.RotateRefreshTokenAsync(
                Stored(host.Configuration, winner.Next),
                Stored(host.Configuration, NewBearer()),
                DateTime.Now.AddDays(7),
                "fixture")).User);
        using var unaffected = host.Http(independent.Access);
        Assert.Equal(HttpStatusCode.OK, (await unaffected.GetAsync("/session-private")).StatusCode);
    }

    [Fact]
    public async Task Access_lifetime_is_bounded_legacy_tokens_are_rejected_and_expired_session_is_denied()
    {
        await using var host = await RealtimeHost.CreateAsync(_sql);
        var d = host.Data;
        var session = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(session.Access);
        Assert.InRange(jwt.ValidTo - DateTime.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
        var signing = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(host.Configuration["Jwt:SecretKey"]!)),
            SecurityAlgorithms.HmacSha256);
        var expiredJwt = new JwtSecurityToken(
            jwt.Issuer,
            host.Configuration["Jwt:Audience"],
            jwt.Claims.Where(c => c.Type is not "exp" and not "nbf" and not "iat"),
            expires: DateTime.UtcNow.AddMinutes(-1),
            signingCredentials: signing);
        using var expiredHttp = host.Http(new JwtSecurityTokenHandler().WriteToken(expiredJwt));
        Assert.Equal(HttpStatusCode.Unauthorized, (await expiredHttp.GetAsync("/session-private")).StatusCode);
        var shortJwt = new JwtSecurityToken(
            jwt.Issuer,
            host.Configuration["Jwt:Audience"],
            jwt.Claims.Where(c => c.Type is not "exp" and not "nbf" and not "iat"),
            expires: DateTime.UtcNow.AddSeconds(3),
            signingCredentials: signing);
        await using (var socket = await host.ConnectTokenAsync(new JwtSecurityTokenHandler().WriteToken(shortJwt)))
            await socket.WaitForClosedAsync();
        using var unbound = host.Http(new JwtTokenService(host.Configuration).GenerateAccessToken(
            d.MemberAUserId,
            d.MemberAUsername,
            "user"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await unbound.GetAsync("/session-private")).StatusCode);
        await using var c = await _sql.OpenConnectionAsync();
        await c.ExecuteAsync(
            "UPDATE dbo.RefreshTokens SET ExpiresAt=DATEADD(minute,-1,GETDATE()) WHERE AuthSessionId=@id",
            new { id = session.Session });
        using var expired = host.Http(session.Access);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/session-private")).StatusCode);
    }
}
