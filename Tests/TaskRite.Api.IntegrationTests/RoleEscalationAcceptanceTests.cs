using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Identity;
using TaskRite.Api.Infrastructure.ProductUserManagement;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.DatabaseMigrator;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Test-only. The unchanged module initializer and signed owned-Docker fixture are mandatory.
public sealed class RoleEscalationAcceptanceTests(SqlServerIntegrationFixture sql) : IClassFixture<SqlServerIntegrationFixture>
{
    const string Grants = "dbo.Enterprise_UserManagement_Grants";

    [Fact]
    public async Task Migration_0054_defaults_FK_replay_and_recreation_in_owned_child_database()
    {
        await using var migrated = await MigratedDatabase.CreateAsync("/work/database/migrations");
        await using (var root = await SqlServerIntegrationFixture.ForOwnedDocker(migrated.ConnectionString).OpenConnectionAsync())
        {
            Assert.Equal("int", await root.ExecuteScalarAsync<string>("""
                SELECT TYPE_NAME(user_type_id)
                FROM sys.columns
                WHERE object_id=OBJECT_ID('dbo.Users') AND name='ID'
                """));
            Assert.Equal(1, await root.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM sys.foreign_keys
                WHERE parent_object_id=OBJECT_ID('dbo.Enterprise_UserManagement_Grants')
                AND referenced_object_id=OBJECT_ID('dbo.Users') AND is_disabled=0
                AND is_not_trusted=0
                """));
            var before = await root.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Grants}");
            Assert.Equal(
                0,
                await new MigrationRunner(TextWriter.Null).RunAsync(new()
                {
                    ConnectionString = migrated.ConnectionString,
                    MigrationsDirectory = "/work/database/migrations"
                }));
            Assert.Equal(before, await root.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Grants}"));
        }
        var target = DockerTestEnvironment.NewDatabaseTarget("RoleMigration");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        try
        {
            var child = SqlServerIntegrationFixture.ForOwnedDocker(target.ConnectionString);
            await using var c = await child.OpenConnectionAsync();
            await c.ExecuteAsync("CREATE TABLE dbo.Users(ID int NOT NULL PRIMARY KEY); INSERT dbo.Users(ID) VALUES(1)");
            var script = await File.ReadAllTextAsync("/work/database/migrations/0054_enterprise_user_management_grants.sql");
            await c.ExecuteAsync(script);
            Assert.Equal(0, await c.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Grants}"));
            await c.ExecuteAsync($"INSERT {Grants}(UserId,GrantedByOperator,ChangeReason) VALUES(1,'synthetic-test','default-disabled')");
            Assert.False(await c.ExecuteScalarAsync<bool>($"SELECT IsEnabled FROM {Grants} WHERE UserId=1"));
            await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync($"""
                INSERT {Grants}(UserId,GrantedByOperator,ChangeReason)
                VALUES(2,'synthetic-test','foreign-key-negative')
                """));
            var version = await c.ExecuteScalarAsync<byte[]>($"SELECT Version FROM {Grants} WHERE UserId=1");
            await c.ExecuteAsync(script);
            Assert.Equal(version, await c.ExecuteScalarAsync<byte[]>($"SELECT Version FROM {Grants} WHERE UserId=1"));
            await c.ExecuteAsync($"DROP TABLE {Grants}");
            await c.ExecuteAsync(script);
            Assert.Equal(0, await c.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Grants}"));
            // A rollback of creation has no effects; reapply creates no grants.
            await using (var tx = c.BeginTransaction())
            {
                await c.ExecuteAsync($"DROP TABLE {Grants}", transaction: tx);
                await c.ExecuteAsync(script, transaction: tx);
                await tx.RollbackAsync();
            }
            Assert.Equal(0, await c.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Grants}"));
        }
        finally
        {
            await DockerTestEnvironment.DropDatabaseAsync(target);
        }
    }

    [Fact]
    public async Task Stale_expected_role_and_competing_role_updates_cannot_both_commit()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        var repo = new ProductUserManagementRepository(sql.Configuration);
        Assert.False(await repo.UpdateProductUserRoleAsync(d.ProductAId, d.MemberAUserId, "CTO", d.ManagerAUserId, "CTO"));
        var first = repo.UpdateProductUserRoleAsync(d.ProductAId, d.MemberAUserId, "Product Owner", d.ManagerAUserId, "Software Developer");
        var second = repo.UpdateProductUserRoleAsync(
            d.ProductAId,
            d.MemberAUserId,
            "Project Manager",
            d.ManagerAUserId,
            "Software Developer");
        var outcomes = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(outcomes.Where(x => x));
        Assert.Equal(outcomes[0] ? "Product Owner" : "Project Manager", await repo.GetProductUserRoleAsync(d.ProductAId, d.MemberAUserId));
    }

    [Fact]
    public async Task Concurrent_uncommitted_grant_revoke_blocks_and_then_denies_user_write()
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        try
        {
            await c.ExecuteAsync($"""
                INSERT {Grants}(UserId,IsEnabled,GrantedByOperator,ChangeReason)
                VALUES(@u,1,'synthetic-test','revoke-race')
                """, new { u = d.ManagerAUserId });
            var before = await c.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Users WHERE ID=@u", new { u = d.MemberAUserId });
            Task<bool> pending;
            await using (var tx = c.BeginTransaction())
            {
                await c.ExecuteAsync($"UPDATE {Grants} SET IsEnabled=0 WHERE UserId=@u", new { u = d.ManagerAUserId }, tx);
                pending = InstancePermissionSqlTests.Users(sql)
                    .UpdateUserAsync(
                        d.MemberAUserId,
                        new() { Mail = "denied@example.invalid", Name = "UNAUTHORIZED_COMMIT", Surname = "Fixture" },
                        d.ManagerAUserId);
                await Task.Delay(150);
                Assert.False(pending.IsCompleted);
                await tx.CommitAsync();
            }
            await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Equal(before, await c.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Users WHERE ID=@u", new { u = d.MemberAUserId }));
        }
        finally
        {
            await c.ExecuteAsync($"DELETE {Grants} WHERE UserId=@u", new { u = d.ManagerAUserId });
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task HTTP_PM_PO_self_promotion_is_forbidden(int roleId)
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        await c.ExecuteAsync(
            "UPDATE dbo.Product_Users SET RoleId=@roleId WHERE Product_ID=@p AND User_ID=@u",
            new { roleId, p = d.ProductAId, u = d.ManagerAUserId });
        await using var host = await Host.Create(sql);
        using var client = await host.Client(d.ManagerAUserId, d.ManagerAUsername);
        using var denied = await client.PutAsJsonAsync(
            "/api/ProductUserManagement",
            new { productId = d.ProductAId, userId = d.ManagerAUserId, roleName = "CTO" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(
            roleId,
            await c.ExecuteScalarAsync<int>(
                "SELECT RoleId FROM dbo.Product_Users WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.ManagerAUserId }));
    }

    [Theory]
    [InlineData("Enterprise", HttpStatusCode.OK)]
    [InlineData("SaaS", HttpStatusCode.Forbidden)]
    public async Task HTTP_explicit_admin_update_is_scoped_to_Enterprise(string mode, HttpStatusCode expected)
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        try
        {
            await c.ExecuteAsync($"""
                INSERT {Grants}(UserId,IsEnabled,GrantedByOperator,ChangeReason)
                VALUES(@u,1,'synthetic-test','mode-negative')
                """, new { u = d.ManagerAUserId });
            await using var host = await Host.Create(sql, mode);
            using var client = await host.Client(d.ManagerAUserId, d.ManagerAUsername);
            using var result = await client.PutAsJsonAsync(
                "/api/user-management/users/" + d.MemberAUserId,
                new { mail = d.MemberAUsername + "@example.invalid", name = "AllowedSynthetic", surname = "Fixture" });
            Assert.Equal(expected, result.StatusCode);
            if (mode == "Enterprise")
                Assert.Equal(
                    "AllowedSynthetic",
                    await c.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Users WHERE ID=@u", new { u = d.MemberAUserId }));
        }
        finally
        {
            await c.ExecuteAsync($"DELETE {Grants} WHERE UserId=@u", new { u = d.ManagerAUserId });
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SQL_invitation_resend_cannot_promote_and_revoked_inviter_cannot_admit(int actorRole)
    {
        await using var d = await TenantIsolationSqlFixture.CreateAsync(sql);
        await using var c = await sql.OpenConnectionAsync();
        var repo = new ProductInvitationRepository(sql.Configuration);
        var email = await c.ExecuteScalarAsync<string>("SELECT Mail FROM dbo.Users WHERE ID=@u", new { u = d.OutsiderBUserId });
        var dto = new InvitationCreateDto
        {
            product_id = d.ProductAId,
            invited_email = email!,
            invited_user_name = "Synthetic invitee",
            role_name = "CTO"
        };
        try
        {
            // A valid CTO invitation must not be reusable by a subsequently downgraded inviter.
            await repo.CreateInvitationAsync(
                dto,
                d.OutsiderBUserId,
                d.ManagerAUserId,
                "CTO",
                Guid.NewGuid().ToString("N"),
                DateTime.UtcNow.AddDays(1));
            await c.ExecuteAsync(
                "UPDATE dbo.Product_Users SET RoleId=@actorRole WHERE Product_ID=@p AND User_ID=@u",
                new { actorRole, p = d.ProductAId, u = d.ManagerAUserId });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.CreateInvitationAsync(
                dto,
                d.OutsiderBUserId,
                d.ManagerAUserId,
                "CTO",
                Guid.NewGuid().ToString("N"),
                DateTime.UtcNow.AddDays(1)));
            dto.role_name = "Software Developer";
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.CreateInvitationAsync(
                dto,
                d.OutsiderBUserId,
                d.ManagerAUserId,
                "Software Developer",
                Guid.NewGuid().ToString("N"),
                DateTime.UtcNow.AddDays(1)));
            await c.ExecuteAsync("DELETE dbo.Product_Invitations WHERE Product_ID=@p", new { p = d.ProductAId });
            var valid = await repo.CreateInvitationAsync(
                dto,
                d.OutsiderBUserId,
                d.ManagerAUserId,
                "Software Developer",
                Guid.NewGuid().ToString("N"),
                DateTime.UtcNow.AddDays(1));
            Assert.True(valid.InvitationId > 0);
            await c.ExecuteAsync(
                "UPDATE dbo.Product_Users SET RoleId=5 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.ManagerAUserId });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.AcceptInvitationAsync(
                valid.InvitationId,
                d.ProductAId,
                d.OutsiderBUserId));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Product_Users WHERE Product_ID=@p AND User_ID=@u",
                    new { p = d.ProductAId, u = d.OutsiderBUserId }));
        }
        finally
        {
            await c.ExecuteAsync("DELETE dbo.Product_Invitations WHERE Product_ID=@p", new { p = d.ProductAId });
        }
    }

    internal sealed class Host : IAsyncDisposable
    {
        WebApplication app = null!;

        public static async Task<Host> Create(SqlServerIntegrationFixture sql, string mode = "Enterprise")
        {
            var h = new Host();
            var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
            b.Configuration.Sources.Clear();
            b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = sql.ConnectionString,
                ["Deployment:Mode"] = mode,
                ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:Issuer"] = "taskrite-tests",
                ["Jwt:Audience"] = "taskrite-tests"
            });
            b.Logging.ClearProviders();
            b.WebHost.UseUrls("http://127.0.0.1:0");
            b.Services.AddTaskRiteAuthentication(b.Configuration);
            b.Services.AddTaskRiteControllers().AddApplicationPart(typeof(TasksController).Assembly);
            b.Services.AddMemoryCache();
            b.Services.AddHttpContextAccessor();
            b.Services.AddSingleton<IAuthSessionValidator, AuthSessionValidator>();
            b.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            b.Services.AddScoped<IProductAccessService, ProductAccessService>();
            b.Services.AddScoped<IUserManagementRepository>(_ => InstancePermissionSqlTests.Users(sql, mode));
            b.Services.AddScoped<IUserManagementService, UserManagementService>();
            b.Services.AddScoped<IProductUserManagementRepository, ProductUserManagementRepository>();
            b.Services.AddScoped<IProductUserManagementService, ProductUserManagementService>();
            b.Services.AddSingleton(InterfaceStub.Make<IAuditLogService>((n, a) => n == "RecordAsync"
                ? Task.CompletedTask
                : throw new InvalidOperationException("No audit reads: " + n)));
            b.Services.AddSingleton(InterfaceStub.Make<IGitLabPermissionService>((n, a) => throw new InvalidOperationException("No GitLab: "
                + n)));
            b.Services.AddSingleton(InterfaceStub.Make<IUserManagementEmailSender>((n, a) => throw new InvalidOperationException("No SMTP: "
                + n)));
            b.Services.AddSingleton(InterfaceStub.Make<IEntitlementService>((n, a) => n == "get_Mode"
                ? (mode == "SaaS" ? DeploymentMode.SaaS : DeploymentMode.Enterprise)
                : throw new InvalidOperationException(n)));
            h.app = b.Build();
            h.app.UseAuthentication();
            h.app.UseAuthorization();
            h.app.MapControllers();
            await h.app.StartAsync();
            return h;
        }

        public async Task<HttpClient> Client(int id, string username)
        {
            var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
            var session = await new AuthRepository(app.Configuration).CreateRefreshTokenAsync(
                id,
                new RefreshTokenFingerprintPolicy(app.Configuration).ForWrite(raw),
                DateTime.Now.AddDays(1),
                "synthetic-owned");
            var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(
                    app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            client.DefaultRequestHeaders.Authorization = new(
                "Bearer",
                new JwtTokenService(app.Configuration).GenerateAccessToken(id, username, "user", session));
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
