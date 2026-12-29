using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Dapper;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Auth;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class JwtMembershipSqlTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    [Trait("Category", "Sql")]
    public async Task Old_and_rotated_JWT_obey_current_product_membership_permissions_and_disabled_user()
    {
        await using var host = await RealtimeHost.CreateAsync(sql, profiles: true);
        var d = host.Data;
        var session = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
        using var old = host.Http(session.Access);
        await using var c = await sql.OpenConnectionAsync();
        async Task Profile(HttpClient client, int product, HttpStatusCode expected)
        {
            using var response = await client.GetAsync("/api/UserProfiles?productId=" + product);
            Assert.Equal(expected, response.StatusCode);
            if (expected != HttpStatusCode.OK)
            {
                var body = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain(d.MemberAUsername, body);
                Assert.DoesNotContain("hoursLogged", body);
            }
        }
        async Task<long> Counts()
            => await c.ExecuteScalarAsync<long>(
                "SELECT (SELECT COUNT_BIG(*) FROM dbo.User_Profiles WHERE User_ID=@user)+(SELECT COUNT_BIG(*) FROM dbo.TimeEntries WHERE DeveloperId=@user)+(SELECT COUNT_BIG(*) FROM dbo.Messages WHERE User_ID=@user)",
                new { user = d.MemberAUserId });
        await Profile(old, d.ProductAId, HttpStatusCode.OK);
        await Profile(old, d.ProductBId, HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NotFound, (await old.GetAsync("/groups/" + d.ProductAId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await old.GetAsync("/api/Chat/groups/" + d.ProductAId)).StatusCode);
        var before = await Counts();
        // Out-of-band membership mutation: every subsequent HTTP request must
        // consult SQL independently of token product claims/cache/session age.
        await c.ExecuteAsync(
            "UPDATE dbo.Product_Users SET Status=0 WHERE Product_ID=@product AND User_ID=@user",
            new { product = d.ProductBId, user = d.MemberAUserId });
        await Profile(old, d.ProductBId, HttpStatusCode.Forbidden);
        await Profile(old, d.ProductAId, HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Forbidden, (await old.GetAsync("/api/Chat/groups/" + d.ProductBId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await old.GetAsync("/api/Chat/groups/" + d.ProductAId)).StatusCode);
        var fingerprint = new RefreshTokenFingerprintPolicy(host.Configuration);
        var next = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        var rotated = await new AuthRepository(host.Configuration).RotateRefreshTokenAsync(
            fingerprint.ForWrite(session.Refresh),
            fingerprint.ForWrite(next),
            DateTime.Now.AddDays(7),
            "taskrite-tests");
        Assert.NotNull(rotated.User);
        using var fresh = host.Http(new JwtTokenService(host.Configuration).GenerateAccessToken(
            rotated.User.UserId,
            rotated.User.Username,
            "user",
            rotated.User.AuthSessionId));
        await Profile(fresh, d.ProductBId, HttpStatusCode.Forbidden);
        await Profile(fresh, d.ProductAId, HttpStatusCode.OK);
        await c.ExecuteAsync("""
            INSERT dbo.Product_User_Permissions(Product_ID,User_ID,Can_Edit_Other_Tasks,Can_Delete_Tasks,Can_Manage_Sprints)
            VALUES(@product,@user,0,0,1)
            """, new { product = d.ProductAId, user = d.MemberAUserId });
        var permissions = await old.GetFromJsonAsync<ProductTaskEffectivePermissionsDto>(
            "/api/tasks/permissions?productId=" + d.ProductAId);
        Assert.NotNull(permissions);
        Assert.True(permissions.CanManageSprints);
        await c.ExecuteAsync("""
            UPDATE dbo.Product_User_Permissions
            SET Can_Manage_Sprints=0
            WHERE Product_ID=@product AND User_ID=@user
            """, new { product = d.ProductAId, user = d.MemberAUserId });
        permissions = await old.GetFromJsonAsync<ProductTaskEffectivePermissionsDto>("/api/tasks/permissions?productId=" + d.ProductAId);
        Assert.NotNull(permissions);
        Assert.False(permissions.CanManageSprints);
        Assert.Equal(before, await Counts());
        await c.ExecuteAsync("UPDATE dbo.Users SET Is_Active=0 WHERE ID=@user", new { user = d.MemberAUserId });
        await Profile(old, d.ProductAId, HttpStatusCode.Unauthorized);
        await Profile(fresh, d.ProductAId, HttpStatusCode.Unauthorized);
        Assert.Null(
            (await new AuthRepository(host.Configuration).RotateRefreshTokenAsync(
                fingerprint.ForWrite(next),
                fingerprint.ForWrite(Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))),
                DateTime.Now.AddDays(7),
                "taskrite-tests")).User);
    }
}
