using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using TaskRite.Api.Infrastructure.SupportTickets;
using TaskRite.Api.Infrastructure.Tasks;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// The existing signed Docker gate forbids native/host SQL before fixture construction.
public sealed class ResourceAuthorizationIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture fixture;
    public ResourceAuthorizationIntegrationTests(SqlServerIntegrationFixture fixture) => this.fixture = fixture;

    private async Task<OwnedDatabase> Database()
    {
        await using (var root = await fixture.OpenConnectionAsync())
        {
            await DockerTestEnvironment.VerifyActualAsync(root);
        }
        var target = DockerTestEnvironment.NewDatabaseTarget("Authorization");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        var db = new OwnedDatabase(target);
        await db.Connection.OpenAsync();
        await DockerTestEnvironment.VerifyActualAsync(db.Connection);
        await db.Connection.ExecuteAsync(@"
CREATE TABLE dbo.Products(ID int PRIMARY KEY,Owner_User_ID int NULL,Manager_User_ID int NULL,Status int,Deleted_At datetime2(0) NULL);
CREATE TABLE dbo.ProductRoles(Id int PRIMARY KEY,[Key] nvarchar(100),IsActive bit);
CREATE TABLE dbo.Product_Users(Product_ID int,User_ID int,RoleId int NULL,Role nvarchar(100),IS_DELETED bit NULL,Status int NULL);
CREATE TABLE dbo.Product_User_Permissions(Product_ID int,User_ID int,Can_Edit_Other_Tasks bit,Can_Manage_Sprints bit,
    Can_Delete_Tasks bit,Can_Assign_Support_Tickets bit);
CREATE TABLE dbo.Principals(ID int PRIMARY KEY,Principal_Type nvarchar(16),User_ID int NULL,Agent_ID int NULL);
CREATE TABLE dbo.Tasks(Id int PRIMARY KEY,ProductId int,IsDeleted bit,AssigneePrincipalId int NULL,AssigneeId int NULL);
CREATE TABLE dbo.Departments(ID int PRIMARY KEY,Product_ID int,Is_Deleted bit);
CREATE TABLE dbo.Department_Users(Department_ID int,User_ID int,Is_Deleted bit);
CREATE TABLE dbo.Support_Tickets(ID int PRIMARY KEY,Product_ID int,Is_Deleted bit,Created_By int,Assigned_To int NULL,
    From_Department int NULL,To_Department int NULL,EmailMailboxId int NULL);
INSERT dbo.Products VALUES(10,1,2,1,NULL),(20,9,NULL,1,NULL);
INSERT dbo.ProductRoles VALUES(1,'member',1);
INSERT dbo.Product_Users
VALUES(10,3,1,'member',0,1),(10,4,1,'member',0,1),(10,5,1,'member',0,1),(10,6,1,'member',0,1),(10,7,1,'member',0,1),
    (10,8,1,'member',0,1),(20,9,1,'member',0,1);
INSERT dbo.Product_User_Permissions VALUES(10,6,1,0,0,0),(10,7,0,1,0,0),(10,8,0,0,1,0);
INSERT dbo.Principals VALUES(100,'USER',4,NULL),(101,'AGENT',NULL,5);
INSERT dbo.Tasks VALUES(10,10,0,100,NULL),(11,10,0,101,5),(20,20,0,NULL,NULL);
INSERT dbo.Departments VALUES(50,10,0),(60,10,0),(70,20,0);
INSERT dbo.Department_Users VALUES(50,5,0),(60,6,0),(70,9,0);
INSERT dbo.Support_Tickets VALUES(100,10,0,3,4,50,60,NULL),(101,20,0,9,NULL,70,70,NULL),(102,10,1,3,4,50,60,NULL),(103,10,0,3,4,50,60,99);
");
        await db.Connection.ExecuteAsync(
            "CREATE VIEW dbo.Support_Tickets_Interactive AS SELECT * FROM dbo.Support_Tickets WHERE EmailMailboxId IS NULL");
        return db;
    }

    [Theory]
    // Product owner (1) and manager (2) hold every product permission implicitly.
    [InlineData(1, true, true, true)]
    [InlineData(2, true, true, true)]
    [InlineData(3, false, false, false)]
    [InlineData(4, true, false, false)]
    [InlineData(6, true, false, false)]
    [InlineData(7, false, true, false)]
    [InlineData(8, false, false, true)]
    public async Task TaskDecisionsUseTheWriterPolicy(int user, bool edit, bool manage, bool delete)
    {
        await using var db = await Database();
        var response = Assert.IsType<OkObjectResult>(await TaskController(db.Configuration, user).GetTaskPermissions(10, default));
        var dto = Assert.IsType<TaskEffectivePermissionsDto>(response.Value);
        Assert.True(dto.CanRead);
        Assert.Equal(edit, dto.CanEditFields);
        Assert.Equal(edit, dto.CanAssignSprints);
        Assert.Equal(manage, dto.CanManageSprints);
        Assert.Equal(delete, dto.CanDelete);
        Assert.Equal(user, dto.UserId);
        Assert.Equal(edit, await TaskWriteAuthorization.CanEditAsync(db.Connection, 10, 10, user));
    }

    [Fact]
    public async Task AgentAndCrossProductNeverInheritHumanOrOwnerEdit()
    {
        await using var db = await Database();
        Assert.False(await TaskWriteAuthorization.CanEditAsync(db.Connection, 11, 10, 5));
        Assert.False(await TaskWriteAuthorization.CanEditAsync(db.Connection, 20, 10, 1));
        Assert.IsType<ForbidResult>(await TaskController(db.Configuration, 9).GetTaskPermissions(10, default));
        await db.Connection.ExecuteAsync("UPDATE dbo.Tasks SET IsDeleted=1 WHERE Id=10");
        Assert.IsType<NotFoundResult>(await TaskController(db.Configuration, 1).GetTaskPermissions(10, default));
    }

    [Fact]
    public async Task RevokedMembershipRoleAndInactiveProductRejectStaleDecisions()
    {
        await using var db = await Database();
        var old = Assert.IsType<OkObjectResult>(await TaskController(db.Configuration, 6).GetTaskPermissions(10, default));
        Assert.True(((TaskEffectivePermissionsDto)old.Value!).CanEditFields);
        await db.Connection.ExecuteAsync("UPDATE dbo.Product_Users SET Status=0 WHERE User_ID=6");
        Assert.False(await TaskWriteAuthorization.CanEditAsync(db.Connection, 10, 10, 6));
        Assert.IsType<ForbidResult>(await TaskController(db.Configuration, 6).GetTaskPermissions(10, default));
        await db.Connection.ExecuteAsync("UPDATE dbo.ProductRoles SET IsActive=0 WHERE Id=1");
        Assert.False(await TaskWriteAuthorization.CanEditAsync(db.Connection, 10, 10, 4));
        await db.Connection.ExecuteAsync("UPDATE dbo.Products SET Status=0 WHERE ID=10");
        Assert.False(await TaskWriteAuthorization.CanEditAsync(db.Connection, 10, 10, 1));
    }

    [Fact]
    public async Task MutationTransactionReauthorizesAfterAConcurrentPermissionRevoke()
    {
        await using var db = await Database();
        Assert.True(await TaskWriteAuthorization.CanEditAsync(db.Connection, 10, 10, 6));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mutation = Task.Run(async () =>
        {
            await gate.Task;
            await using var c = new SqlConnection(db.Target.ConnectionString);
            await c.OpenAsync();
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync();
            var allowed = await TaskWriteAuthorization.CanEditAsync(c, 10, 10, 6, tx: tx);
            await tx.RollbackAsync();
            return allowed;
        });
        await db.Connection.ExecuteAsync("UPDATE dbo.Product_User_Permissions SET Can_Edit_Other_Tasks=0 WHERE User_ID=6");
        gate.SetResult();
        Assert.False(await mutation);
    }

    [Theory]
    [InlineData(3, true, false)]
    [InlineData(4, true, false)]
    [InlineData(5, true, true)]
    [InlineData(6, true, true)]
    [InlineData(7, false, false)]
    [InlineData(1, false, false)]
    [InlineData(2, false, false)]
    [InlineData(9, false, false)]
    public async Task InteractiveReadParityDoesNotGrantAssignmentOrDelete(int user, bool read, bool delete)
    {
        await using var db = await Database();
        Assert.Equal(read, await InteractiveTicketAuthorization.CanReadAsync(db.Connection, 10, 100, user));
        Assert.Equal(delete, await InteractiveTicketAuthorization.CanDeleteAsync(db.Connection, 10, 100, user));
        Assert.Equal(delete, await InteractiveTicketAuthorization.CanUseDepartmentScopeAsync(db.Connection, 10, 100, user));
        var count = await db.Connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.Support_Tickets_Interactive st WHERE st.ID=100 AND st.Product_ID=@ProductId AND "
                + InteractiveTicketAuthorization.VisiblePredicate,
            new { ProductId = 10, UserId = user });
        Assert.Equal(read, count == 1);
        var repository = new SupportTicketDetailRepository(db.Configuration);
        Assert.Equal(read, await repository.CanAccessTicketAsync(10, 100, user));
        Assert.Equal(user is 1 or 2, await InteractiveTicketAuthorization.CanAssignAsync(db.Connection, 10, user));
    }

    [Fact]
    public async Task InteractiveControllerCreatorCanReplyButCannotAssignOrDelete()
    {
        await using var db = await Database();
        var controller = new InteractiveTicketPermissionsController(new InteractiveTicketPermissionsService(db.Configuration));
        SetUser(controller, 3);
        var result = Assert.IsType<OkObjectResult>(await controller.GetPermissions(10, 100, default));
        var rights = Assert.IsType<InteractiveTicketPermissionsDto>(result.Value);
        Assert.True(rights.CanRead);
        Assert.True(rights.CanReply);
        Assert.True(rights.CanUpdate);
        Assert.False(rights.CanAssign);
        Assert.False(rights.CanDelete);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var access = new WorkItemAccessService(db.Configuration, new ProductAccessService(db.Configuration));
        Assert.True(await access.CanAccessSupportTicketAsync(100, 3));
        await db.Connection.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE User_ID=3");
        Assert.False(await access.CanAccessSupportTicketAsync(100, 3));
    }

    [Fact]
    public async Task InteractiveDepartmentRevokeCrossProductDeletedAndMailboxStayClosed()
    {
        await using var db = await Database();
        Assert.True(await InteractiveTicketAuthorization.CanReadAsync(db.Connection, 10, 100, 5));
        await db.Connection.ExecuteAsync("UPDATE dbo.Department_Users SET Is_Deleted=1 WHERE User_ID=5");
        Assert.False(await InteractiveTicketAuthorization.CanReadAsync(db.Connection, 10, 100, 5));
        Assert.False(await InteractiveTicketAuthorization.CanReadAsync(db.Connection, 20, 100, 3));
        Assert.False(await InteractiveTicketAuthorization.CanReadAsync(db.Connection, 10, 102, 3));
        Assert.False(await InteractiveTicketAuthorization.CanReadAsync(db.Connection, 10, 103, 3));
    }

    [Fact]
    public async Task DepartmentManagerLabelWithoutDepartmentMembershipIsNotAResourceGrant()
    {
        await using var db = await Database();
        await db.Connection.ExecuteAsync("""
            INSERT dbo.ProductRoles
            VALUES(2,'department-manager',1);
            UPDATE dbo.Product_Users
            SET RoleId=2
            WHERE User_ID=7
            """);
        Assert.False(await InteractiveTicketAuthorization.CanReadAsync(db.Connection, 10, 100, 7));
    }

    [Fact]
    public async Task GitLabRepositoryUsesActiveProductMembershipWithoutAccountWideBypass()
    {
        await using var db = await Database();
        var repository = new GitLabPermissionRepository(db.Configuration);
        Assert.True(await repository.IsProductMemberAsync(10, 1));
        Assert.True(await repository.IsProductMemberAsync(10, 6));
        Assert.False(await repository.IsProductMemberAsync(10, 9));
        await db.Connection.ExecuteAsync("UPDATE dbo.Product_Users SET Status=0 WHERE User_ID=6");
        Assert.False(await repository.IsProductMemberAsync(10, 6));
        await db.Connection.ExecuteAsync("UPDATE dbo.ProductRoles SET IsActive=0 WHERE Id=1");
        Assert.False(await repository.IsProductMemberAsync(10, 7));
        await db.Connection.ExecuteAsync("UPDATE dbo.Products SET Status=0 WHERE ID=10");
        Assert.False(await repository.IsProductMemberAsync(10, 1));
    }

    private static TaskEffectivePermissionsController TaskController(IConfiguration config, int user)
    {
        var c = new TaskEffectivePermissionsController(new TaskEffectivePermissionsService(config));
        SetUser(c, user);
        return c;
    }

    private static void SetUser(ControllerBase controller, int user)
        => controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, user.ToString()) }, "fixture"))
            }
        };

    private sealed class OwnedDatabase(SqlConnectionStringBuilder target) : IAsyncDisposable
    {
        public SqlConnectionStringBuilder Target { get; } = target;
        public SqlConnection Connection { get; } = new(target.ConnectionString);

        public IConfiguration Configuration { get; } = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { { "ConnectionStrings:Default", target.ConnectionString } })
            .Build();

        public async ValueTask DisposeAsync()
        {
            await Connection.DisposeAsync();
            await DockerTestEnvironment.DropDatabaseAsync(Target);
        }
    }
}
