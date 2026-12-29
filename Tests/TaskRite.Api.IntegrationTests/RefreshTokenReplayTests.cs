using System.Net;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Infrastructure.Auth;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class RefreshTokenReplayTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    private static string Bearer() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    private static string Stored(RealtimeHost host, string raw) => new RefreshTokenFingerprintPolicy(host.Configuration).ForWrite(raw);

    [Fact]
    public async Task Consumed_token_and_lost_response_retry_revoke_successor_access_but_not_independent_device()
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        var a = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var other = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var repo = new AuthRepository(host.Configuration);
        var b = Bearer();
        var rotation = await repo.RotateRefreshTokenAsync(Stored(host, a.Refresh), Stored(host, b), DateTime.Now.AddDays(7), "synthetic");
        Assert.True(rotation.Revoked);
        Assert.Equal(a.Session, rotation.User!.AuthSessionId);
        using var access = host.Http(a.Access);
        using var unaffected = host.Http(other.Access);
        Assert.Equal(HttpStatusCode.OK, (await access.GetAsync("/session-private")).StatusCode);
        Assert.Null(
            (await repo.RotateRefreshTokenAsync(Stored(host, a.Refresh), Stored(host, Bearer()), DateTime.Now.AddDays(7), "retry")).User);
        Assert.Null(
            (await repo.RotateRefreshTokenAsync(Stored(host, b), Stored(host, Bearer()), DateTime.Now.AddDays(7), "synthetic")).User);
        Assert.Equal(HttpStatusCode.Unauthorized, (await access.GetAsync("/session-private")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await unaffected.GetAsync("/session-private")).StatusCode);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("expired-consumed")]
    [InlineData("logged-out")]
    public async Task Non_replay_rejections_cannot_revoke_an_unrelated_family(string state)
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        var a = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var other = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var repo = new AuthRepository(host.Configuration);
        var b = Bearer();
        Assert.True(
            (await repo.RotateRefreshTokenAsync(Stored(host, a.Refresh), Stored(host, b), DateTime.Now.AddDays(7), "synthetic")).Revoked);
        if (state == "expired-consumed")
        {
            await using var c = await sql.OpenConnectionAsync();
            await c.ExecuteAsync(
                "UPDATE RefreshTokens SET ExpiresAt=DATEADD(day,-1,SYSUTCDATETIME()) WHERE Token=@token",
                new { token = Stored(host, a.Refresh) });
        }
        if (state == "logged-out")
            Assert.True(await repo.RevokeRefreshTokenAsync(Stored(host, b), d.MemberAUserId));
        var rejected = state == "unknown" ? Bearer() : a.Refresh;
        Assert.Null(
            (await repo.RotateRefreshTokenAsync(
                Stored(host, rejected),
                Stored(host, Bearer()),
                DateTime.Now.AddDays(7),
                "synthetic")).User);
        using var access = host.Http(other.Access);
        Assert.Equal(HttpStatusCode.OK, (await access.GetAsync("/session-private")).StatusCode);
        if (state != "logged-out")
            Assert.True(
                (await repo.RotateRefreshTokenAsync(
                    Stored(host, b),
                    Stored(host, Bearer()),
                    DateTime.Now.AddDays(7),
                    "synthetic")).Revoked);
        else
            Assert.Null(
                (await repo.RotateRefreshTokenAsync(Stored(host, b), Stored(host, Bearer()), DateTime.Now.AddDays(7), "synthetic")).User);
    }

    [Fact]
    public async Task Failed_rotation_insert_rolls_back_consumption_and_does_not_report_success()
    {
        await using var host = await RealtimeHost.CreateAsync(sql);
        var d = host.Data;
        var a = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        var repo = new AuthRepository(host.Configuration);
        await using var c = await sql.OpenConnectionAsync();
        var trigger = "RotationFailure_" + Guid.NewGuid().ToString("N");
        await c.ExecuteAsync($"""
            CREATE TRIGGER dbo.[{trigger}] ON dbo.RefreshTokens AFTER INSERT AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE UserId={d.MemberAUserId}) THROW 51000,
                'Synthetic owned fixture failure',1;
            END
            """);
        try
        {
            await Assert.ThrowsAsync<SqlException>(() => repo.RotateRefreshTokenAsync(
                Stored(host, a.Refresh),
                Stored(host, Bearer()),
                DateTime.Now.AddDays(7),
                "synthetic"));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>(
                    "SELECT CAST(IsRevoked AS int) FROM RefreshTokens WHERE Token=@token",
                    new { token = Stored(host, a.Refresh) }));
            using var access = host.Http(a.Access);
            Assert.Equal(HttpStatusCode.OK, (await access.GetAsync("/session-private")).StatusCode);
        }
        finally
        {
            await c.ExecuteAsync($"DROP TRIGGER dbo.[{trigger}]");
        }
        Assert.True(
            (await repo.RotateRefreshTokenAsync(
                Stored(host, a.Refresh),
                Stored(host, Bearer()),
                DateTime.Now.AddDays(7),
                "synthetic")).Revoked);
    }
}
