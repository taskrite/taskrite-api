using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Departments;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// No connection/config/environment input. Only owned GUID catalogs on local LocalDB.
public sealed class MembershipSqlFixture : IAsyncLifetime
{
    readonly List<string> catalogs = new();
    static string Master => DockerTestEnvironment.MasterConnection;
    public SqlServerIntegrationFixture Fresh { get; private set; } = null!;
    public SqlServerIntegrationFixture Legacy { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        try
        {
            Fresh = await CreateAsync(false);
            Legacy = await CreateAsync(true);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    async Task<SqlServerIntegrationFixture> CreateAsync(bool legacy)
    {
        var name = "TaskRite_OlderSchemaMembership_" + Guid.NewGuid().ToString("N") + "_Test";
        await using var master = new SqlConnection(Master);
        await master.ExecuteAsync($"CREATE DATABASE [{name}] COLLATE Turkish_CI_AS");
        catalogs.Add(name);
        var cs = new SqlConnectionStringBuilder(Master) { InitialCatalog = name }.ConnectionString;
        var fixture = SqlServerIntegrationFixture.ForOwnedCatalog(cs);
        await using var c = await fixture.OpenConnectionAsync();
        await LegacyRegressionProfile.InstallAsync(c, freshStorageVariant: !legacy);
        return fixture;
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var c = new SqlConnection(Master);
        foreach (var name in catalogs.ToArray())
        {
            if (!Regex.IsMatch(name, "^TaskRite_OlderSchemaMembership_[a-f0-9]{32}_Test$"))
                throw new InvalidOperationException("Unowned test catalog");
            await c.ExecuteAsync($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            catalogs.Remove(name);
        }
    }
}

public sealed class MembershipRevocationIntegrationTests(MembershipSqlFixture sql) : IClassFixture<MembershipSqlFixture>
{
    [Theory]
    [InlineData(false, "SaaS")]
    [InlineData(true, "SaaS")]
    [InlineData(false, "Enterprise")]
    [InlineData(true, "Enterprise")]
    public async Task CategoryHttpScopeAndAtomicAssignments(bool legacy, string mode)
    {
        var fixture = legacy ? sql.Legacy : sql.Fresh;
        await using var host = await RealtimeHost.CreateAsync(fixture, departments: true, mode: mode);
        var d = host.Data;
        await using var c = await fixture.OpenConnectionAsync();
        var owned = new List<int>();
        var departments = new List<int>();
        try
        {
            // Real quota path uses the seeded Free plan; no authorization or SQL mocks.
            await c.ExecuteAsync("""
                INSERT dbo.Subscriptions(AccountId,PlanId,Status)
                SELECT AccountId,(SELECT Id FROM Plans WHERE Code='free'),'active'
                FROM Products
                WHERE ID IN @ids
                """, new { ids = new[] { d.ProductAId, d.ProductBId } });
            var a = await host.CreateSessionAsync(d.ManagerAUserId, d.ManagerAUsername);
            var b = await host.CreateSessionAsync(d.OutsiderBUserId, d.OutsiderBUsername);
            var member = await host.CreateSessionAsync(d.MemberAUserId, d.MemberAUsername);
            using var ha = host.Http(a.Access);
            using var hb = host.Http(b.Access);
            using var hm = host.Http(member.Access);
            var prefix = d.RunKey;
            var created = await ha.PostAsJsonAsync(
                $"api/products/{d.ProductAId}/department-categories",
                new { Name = prefix + "-private", Code = prefix + "PRIVATE", Description = "private company context" });
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var cat = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("category").GetProperty("id").GetInt32();
            owned.Add(cat);
            Assert.Equal(
                d.ProductAId,
                await c.ExecuteScalarAsync<int>("SELECT Product_ID FROM Department_Categories WHERE ID=@cat", new { cat }));
            Assert.Equal(
                0,
                await c.ExecuteScalarAsync<int>("SELECT CAST(Is_System AS int) FROM Department_Categories WHERE ID=@cat", new { cat }));
            async Task<int> Seed(string suffix, int? product, bool system, bool active, int? creator)
            {
                var id = await c.ExecuteScalarAsync<int>("""
                    INSERT Department_Categories(Product_ID,Code,Name,Is_System,Is_Active,Created_By)
                    VALUES(@product,@code,@code,@system,@active,@creator);
                    SELECT CAST(SCOPE_IDENTITY() AS int)
                    """, new { product, code = prefix + suffix, system, active, creator });
                owned.Add(id);
                return id;
            }
            var global = await Seed("SYSTEM", null, true, true, null);
            var ambiguous = await Seed("LEGACY", null, false, true, d.ManagerAUserId);
            var forged = await Seed("FLAGGED", null, true, true, d.ManagerAUserId);
            var inactive = await Seed("INACTIVE", d.ProductAId, false, false, d.ManagerAUserId);
            var foreign = await Seed("FOREIGN", d.ProductBId, false, true, d.OutsiderBUserId);
            async Task<int[]> Categories(HttpClient h, int product)
            {
                var response = await h.GetAsync($"api/products/{product}/department-categories");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("categories")
                    .EnumerateArray()
                    .Select(x => x.GetProperty("id").GetInt32())
                    .ToArray();
            }
            var list = await Categories(ha, d.ProductAId);
            Assert.Contains(cat, list);
            Assert.Contains(global, list);
            foreach (var id in new[] { ambiguous, forged, inactive, foreign })
                Assert.DoesNotContain(id, list);
            Assert.DoesNotContain(cat, await Categories(hb, d.ProductBId));
            Assert.Equal(HttpStatusCode.Forbidden, (await hb.GetAsync($"api/products/{d.ProductAId}/department-categories")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await hm.PostAsJsonAsync($"api/products/{d.ProductAId}/department-categories", new { Name = "unauthorized" })).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await hb.PostAsJsonAsync($"api/products/{d.ProductAId}/department-categories", new { Name = "unauthorized" })).StatusCode);
            // No normal-user category UPDATE/DELETE endpoint; attempts do not mutate trusted globals.
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await ha.PutAsJsonAsync(
                    $"api/products/{d.ProductAId}/department-categories/{global}",
                    new { Name = "overwrite" })).StatusCode);
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await ha.DeleteAsync($"api/products/{d.ProductAId}/department-categories/{global}")).StatusCode);
            foreach (var id in new[] { foreign, ambiguous, forged, inactive })
                Assert.Equal(
                    HttpStatusCode.BadRequest,
                    (await ha.PostAsJsonAsync(
                        $"api/products/{d.ProductAId}/departments",
                        new { Name = prefix + "bad", CategoryId = id })).StatusCode);
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await hb.PostAsJsonAsync(
                    $"api/products/{d.ProductBId}/departments",
                    new { Name = prefix + "bad", CategoryId = cat })).StatusCode);
            var ok = await ha.PostAsJsonAsync(
                $"api/products/{d.ProductAId}/departments",
                new { Name = prefix + "department", CategoryId = cat });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            var department = (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("department").GetProperty("id").GetInt32();
            departments.Add(department);
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await ha.PutAsJsonAsync(
                    $"api/products/{d.ProductAId}/departments/{department}",
                    new { Name = prefix + "department", CategoryId = foreign })).StatusCode);
            Assert.Equal(
                cat,
                await c.ExecuteScalarAsync<int>("SELECT Category_ID FROM Departments WHERE ID=@department", new { department }));
            // Repository guard is real SQL: callers cannot bypass scope by skipping service validation.
            var repo = new DepartmentRepository(host.Configuration);
            await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => repo.UpdateAsync(
                department,
                new() { Name = "bad", CategoryId = foreign }));
            await Assert.ThrowsAsync<DepartmentCategoryUnavailableException>(() => repo.CreateAsync(
                d.ProductAId,
                d.ManagerAUserId,
                new() { Name = "bad", CategoryId = foreign }));
            // Pre-existing invalid FK references must not disclose the other category through detail/list.
            await c.ExecuteAsync("UPDATE Departments SET Category_ID=@foreign WHERE ID=@department", new { foreign, department });
            var detail = await ha.GetAsync($"api/products/{d.ProductAId}/departments/{department}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            Assert.DoesNotContain(prefix + "FOREIGN", await detail.Content.ReadAsStringAsync());
            var all = await ha.GetStringAsync($"api/products/{d.ProductAId}/departments");
            Assert.DoesNotContain(prefix + "FOREIGN", all);
            // Same account, different product still has a separate custom category namespace.
            var sameAccountProduct = await c.ExecuteScalarAsync<int>("""
                INSERT Products(Name,Owner_User_ID,Manager_User_ID,Status,AccountId)
                SELECT @name,Owner_User_ID,Manager_User_ID,1,AccountId
                FROM Products
                WHERE ID=@id;
                SELECT CAST(SCOPE_IDENTITY() AS int)
                """, new { name = prefix + "same", id = d.ProductAId });
            try
            {
                Assert.DoesNotContain(cat, await Categories(ha, sameAccountProduct));
                Assert.False(
                    await new DepartmentCategoryRepository(host.Configuration).DepartmentCategoryExistsAsync(sameAccountProduct, cat));
            }
            finally
            {
                await c.ExecuteAsync("DELETE Products WHERE ID=@id", new { id = sameAccountProduct });
            }
            // Cached positive authorization must not survive direct DB status revocation.
            Assert.Equal(HttpStatusCode.OK, (await hm.GetAsync($"api/products/{d.ProductAId}/department-categories")).StatusCode);
            await c.ExecuteAsync(
                "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
                new { p = d.ProductAId, u = d.MemberAUserId });
            Assert.Equal(HttpStatusCode.Forbidden, (await hm.GetAsync($"api/products/{d.ProductAId}/department-categories")).StatusCode);
        }
        finally
        {
            await c.ExecuteAsync("""
                DELETE Departments
                WHERE ID IN @ids;
                DELETE Department_Categories
                WHERE ID IN @cats;
                DELETE Subscriptions
                WHERE AccountId IN (SELECT AccountId FROM Products WHERE ID IN @products)
                """, new { ids = departments, cats = owned, products = new[] { d.ProductAId, d.ProductBId } });
        }
    }

    [Theory]
    [InlineData(false, "Status")]
    [InlineData(true, "Status")]
    [InlineData(false, "Deleted")]
    [InlineData(true, "Deleted")]
    [InlineData(false, "Role")]
    [InlineData(true, "Role")]
    public async Task LiveSocketsAndAllProductDeliveryTargetsRespectRevocation(bool legacy, string deny)
    {
        var fixture = legacy ? sql.Legacy : sql.Fresh;
        await using var host = await RealtimeHost.CreateAsync(fixture);
        var d = host.Data;
        await using var c = await fixture.OpenConnectionAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var rest = new ProductAccessService(host.Configuration);
        await using var tab = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await using var tab2 = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
        await using var owner = await host.ConnectAsync(d.ManagerAUserId, d.ManagerAUsername);
        await using var other = await host.ConnectAsync(d.OutsiderBUserId, d.OutsiderBUsername);
        foreach (var t in new[] { tab, tab2, owner })
        {
            await t.InvokeAsync("JoinProductGroup", d.ProductAId);
            await t.InvokeAsync("JoinGroup", d.GroupAId);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.InvokeAsync("JoinProductGroup", d.ProductAId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tab.InvokeAsync("JoinProductGroup", int.MaxValue));
        Assert.True(await rest.HasAccessAsync(d.ProductAId, d.MemberAUserId));
        var first = Guid.NewGuid().ToString("N");
        await host.Hub.Clients
            .Group($"product_{d.ProductAId}")
            .SendAsync("MembershipProbe", new { marker = first, productId = d.ProductAId, secret = "allowed" });
        await host.BarrierAsync(tab, first);
        Assert.True(tab.Has("MembershipProbe", first));
        try
        {
            var mutation = deny switch
            {
                "Status" => "UPDATE Product_Users SET Status=0 WHERE Product_ID=@p AND User_ID=@u",
                "Deleted" => "UPDATE Product_Users SET IS_DELETED=1 WHERE Product_ID=@p AND User_ID=@u",
                _ => "UPDATE ProductRoles SET IsActive=0 WHERE Id=5"
            };
            await c.ExecuteAsync(mutation, new { p = d.ProductAId, u = d.MemberAUserId });
            Assert.False(await rest.HasAccessAsync(d.ProductAId, d.MemberAUserId));
            Assert.False(await TaskAccessPolicy.HasProductAccessAsync(c, d.ProductAId, d.MemberAUserId));
            var marker = Guid.NewGuid().ToString("N");
            var payload = new { marker, productId = d.ProductAId, secret = "must not arrive" };
            await host.Hub.Clients.Group($"product_{d.ProductAId}").SendAsync("MembershipProbe", payload);
            await host.Hub.Clients.Group($"group_{d.GroupAId}").SendAsync("MembershipProbe", payload);
            await host.Hub.Clients.User(d.MemberAUserId.ToString()).SendAsync("MembershipProbe", payload);
            await host.Hub.Clients
                .Users(new[] { d.MemberAUserId.ToString(), d.OutsiderBUserId.ToString() })
                .SendAsync("MembershipProbe", payload);
            await host.Hub.Clients.Client(tab.Id).SendAsync("MembershipProbe", payload);
            await host.Hub.Clients.Clients(new[] { tab.Id, tab2.Id, other.Id }).SendAsync("MembershipProbe", payload);
            await host.Hub.Clients.All.SendAsync("MembershipProbe", payload);
            foreach (var t in new[] { tab, tab2, other })
            {
                await host.BarrierAsync(t, marker);
                Assert.False(t.Has("MembershipProbe", marker));
            }
            await host.BarrierAsync(owner, marker);
            Assert.True(owner.Has("MembershipProbe", marker));
            await using var reconnect = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
            await Assert.ThrowsAsync<InvalidOperationException>(() => reconnect.InvokeAsync("JoinProductGroup", d.ProductAId));
            await Assert.ThrowsAsync<InvalidOperationException>(() => reconnect.InvokeAsync("JoinGroup", d.GroupAId));
            await host.BarrierAsync(reconnect, marker);
            Assert.False(reconnect.Has("MembershipProbe", marker));
        }
        finally
        {
            await c.ExecuteAsync("UPDATE ProductRoles SET IsActive=1 WHERE Id=5");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MembershipIsNotTaskEditingOrAccountAdministration(bool legacy)
    {
        var fixture = legacy ? sql.Legacy : sql.Fresh;
        await using var host = await RealtimeHost.CreateAsync(fixture);
        var d = host.Data;
        await using var c = await fixture.OpenConnectionAsync();
        var basePolicy = new ProductAccessService(host.Configuration);
        var role = await c.ExecuteScalarAsync<int>("""
            DECLARE @id int=(SELECT MAX(Id)+1 FROM ProductRoles);
            INSERT ProductRoles(Id,[Key],Name,Description,CanManageMembers,CanAccessDeliveryControl,CanAccessBilling,SortOrder,
                IsActive)
            VALUES(@id,'test_custom','Custom','fixture',0,0,0,1,1);
            SELECT @id
            """);
        try
        {
            await c.ExecuteAsync(
                (legacy
                    ? "UPDATE Product_Users SET RoleId=@role,Status=NULL,IS_DELETED=NULL WHERE Product_ID=@p AND User_ID=@u"
                    : "UPDATE Product_Users SET RoleId=@role,Status=1,IS_DELETED=0 WHERE Product_ID=@p AND User_ID=@u"),
                new { role, p = d.ProductAId, u = d.MemberAUserId });
            Assert.True(await basePolicy.HasAccessAsync(d.ProductAId, d.MemberAUserId));
            Assert.False(await TaskAccessPolicy.HasProductAccessAsync(c, d.ProductAId, d.MemberAUserId));
            await using var custom = await host.ConnectAsync(d.MemberAUserId, d.MemberAUsername);
            await custom.InvokeAsync("JoinProductGroup", d.ProductAId);
            var marker = Guid.NewGuid().ToString("N");
            await host.Hub.Clients
                .Group($"product_{d.ProductAId}")
                .SendAsync("ProductColumnUpdated", new { marker, productId = d.ProductAId });
            await host.BarrierAsync(custom, marker);
            Assert.True(custom.Has("ProductColumnUpdated", marker));
            var taskMarker = Guid.NewGuid().ToString("N");
            await host.Hub.Clients
                .Group($"product_{d.ProductAId}")
                .SendAsync("TaskUpdated", new { marker = taskMarker, productId = d.ProductAId, title = "restricted task" });
            await host.Hub.Clients
                .User(d.MemberAUserId.ToString())
                .SendAsync("TaskUpdated", new { marker = taskMarker, productId = d.ProductAId, title = "restricted task" });
            await host.BarrierAsync(custom, taskMarker);
            Assert.False(custom.Has("TaskUpdated", taskMarker));
            // Account owner/admin alone is not a product grant. Remove the viewer's product membership.
            await c.ExecuteAsync("""
                DELETE Product_Users
                WHERE Product_ID=@p AND User_ID=@u;
                INSERT AccountUsers(AccountId,UserId,Role)
                SELECT AccountId,@u,'admin'
                FROM Products
                WHERE ID=@p
                """, new { p = d.ProductAId, u = d.ViewerAUserId });
            try
            {
                Assert.False(await basePolicy.HasAccessAsync(d.ProductAId, d.ViewerAUserId));
                await using var accountAdmin = await host.ConnectAsync(d.ViewerAUserId, d.ViewerAUsername);
                await Assert.ThrowsAsync<InvalidOperationException>(() => accountAdmin.InvokeAsync("JoinProductGroup", d.ProductAId));
                var denied = Guid.NewGuid().ToString("N");
                await host.Hub.Clients
                    .User(d.ViewerAUserId.ToString())
                    .SendAsync("MembershipProbe", new { marker = denied, productId = d.ProductAId });
                await host.BarrierAsync(accountAdmin, denied);
                Assert.False(accountAdmin.Has("MembershipProbe", denied));
            }
            finally
            {
                await c.ExecuteAsync("DELETE AccountUsers WHERE UserId=@u", new { u = d.ViewerAUserId });
            }
            Assert.True(await basePolicy.HasAccessAsync(d.ProductAId, d.ManagerAUserId));
        }
        finally
        {
            await c.ExecuteAsync("UPDATE Product_Users SET RoleId=5 WHERE RoleId=@role;DELETE ProductRoles WHERE Id=@role", new { role });
        }
    }
}
