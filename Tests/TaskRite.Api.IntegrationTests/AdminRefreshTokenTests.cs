using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Admin.Models;
using TaskRite.Api.Infrastructure.Admin;
using TaskRite.Api.Infrastructure.Auth;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class AdminRefreshTokenTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    private static string Hash() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private async Task WithAdmin(Func<int, SystemAdminAuthRepository, Task> test)
    {
        await using var c = await sql.OpenConnectionAsync();
        var name = "test_admin_" + Guid.NewGuid().ToString("N");
        var id = await c.ExecuteScalarAsync<int>("""
            INSERT dbo.System_Admin_Users(Username,Email,DisplayName,PasswordHash)
            VALUES(@name,@email,'Synthetic','synthetic');
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """, new { name, email = name + "@example.invalid" });
        try
        {
            await test(id, new SystemAdminAuthRepository(sql.Configuration));
        }
        finally
        {
            await c.ExecuteAsync(
                "DELETE dbo.System_Admin_RefreshTokens WHERE AdminUserId=@id; DELETE dbo.System_Admin_Users WHERE Id=@id",
                new { id });
        }
    }

    private Task Create(SystemAdminAuthRepository r, int id, string hash)
        => r.CreateRefreshTokenAsync(id, hash, DateTime.UtcNow.AddDays(1), "synthetic");

    private Task<SystemAdminRecord?> Rotate(SystemAdminAuthRepository r, string a, string b)
        => r.RotateRefreshTokenAsync(a, b, DateTime.UtcNow.AddDays(1), "synthetic");

    [Fact]
    public Task Reuse_revokes_entire_successor_chain_and_preserves_independent_root() => WithAdmin(async (id, r) =>
    {
        var a = Hash();
        var b = Hash();
        var c = Hash();
        var independent = Hash();
        await Create(r, id, a);
        await Create(r, id, independent);
        Assert.NotNull(await Rotate(r, a, b));
        Assert.NotNull(await Rotate(r, b, c));
        Assert.Null(await Rotate(r, a, Hash()));
        Assert.Null(await Rotate(r, c, Hash()));
        Assert.NotNull(await Rotate(r, independent, Hash()));
    });

    [Fact]
    public Task Concurrent_refresh_has_one_winner_and_reuse_revokes_that_winner() => WithAdmin(async (id, r) =>
    {
        for (var i = 0; i < 6; i++)
        {
            var root = Hash();
            await Create(r, id, root);
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            {
                var next = Hash();
                return (Admin: await Rotate(r, root, next), Next: next);
            }));
            var winner = Assert.Single(results.Where(x => x.Admin is not null));
            Assert.Null(await Rotate(r, winner.Next, Hash()));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Logout_from_old_token_or_sid_revokes_successor(bool sid) => WithAdmin(async (id, r) =>
    {
        var a = Hash();
        var b = Hash();
        await Create(r, id, a);
        Assert.NotNull(await Rotate(r, a, b));
        if (sid)
        {
            var p = new ClaimsPrincipal(new ClaimsIdentity(
                new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, id.ToString()),
                    new Claim(ClaimTypes.Role, "system_admin"),
                    new Claim("sid", Guid.Parse(a[..32]).ToString())
                },
                "synthetic"));
            await new AuthSessionValidator(sql.Configuration).RevokeAsync(p);
        }
        else
            await r.RevokeRefreshTokenAsync(a);
        Assert.Null(await Rotate(r, b, Hash()));
    });

    [Fact]
    public Task Concurrent_logout_and_rotation_cannot_leave_active_child() => WithAdmin(async (id, r) =>
    {
        for (var i = 0; i < 12; i++)
        {
            var root = Hash();
            var child = Hash();
            await Create(r, id, root);
            await Task.WhenAll(Rotate(r, root, child), r.RevokeRefreshTokenAsync(root));
            Assert.Null(await Rotate(r, child, Hash()));
        }
    });

    [Fact]
    public Task Sql_failure_rolls_back_parent_consumption() => WithAdmin(async (id, r) =>
    {
        var root = Hash();
        var duplicate = Hash();
        await Create(r, id, root);
        await Create(r, id, duplicate);
        await Assert.ThrowsAsync<SqlException>(() => Rotate(r, root, duplicate));
        Assert.NotNull(await Rotate(r, root, Hash()));
    });

    [Fact]
    public Task Http_new_admin_jwt_dies_after_replay_while_other_device_survives() => WithAdmin(async (id, r) =>
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var root = Hash();
        var child = Hash();
        var other = Hash();
        await Create(r, id, root);
        await Create(r, id, other);
        Assert.NotNull(await Rotate(r, root, child));
        using var current = host.Http(new JwtTokenService(host.Configuration).GenerateAccessToken(
            id,
            "synthetic",
            "system_admin",
            Guid.Parse(child[..32])));
        using var device = host.Http(new JwtTokenService(host.Configuration).GenerateAccessToken(
            id,
            "synthetic",
            "system_admin",
            Guid.Parse(other[..32])));
        Assert.Equal(HttpStatusCode.OK, (await current.GetAsync("/session-private")).StatusCode);
        Assert.Null(await Rotate(r, root, Hash()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await current.GetAsync("/session-private")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await device.GetAsync("/session-private")).StatusCode);
    });
}
