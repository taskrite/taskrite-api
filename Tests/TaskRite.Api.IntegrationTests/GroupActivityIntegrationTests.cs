using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Realtime;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class GroupActivityIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _fixture;
    public GroupActivityIntegrationTests(SqlServerIntegrationFixture fixture) => _fixture = fixture;

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ChangesAndActivityAreAtomicIdempotentAndPublishedToGroupMembers()
    {
        var database = "TaskRite_GroupActivity_" + Guid.NewGuid().ToString("N") + "_Integration_Test";
        var builder = new SqlConnectionStringBuilder(_fixture.ConnectionString) { InitialCatalog = "master" };
        await using var master = new SqlConnection(builder.ConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"CREATE DATABASE [{database}]");
        try
        {
            builder.InitialCatalog = database;
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = builder.ConnectionString })
                .Build();
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            await connection.ExecuteAsync(@"
                CREATE TABLE dbo.Users (ID int PRIMARY KEY, Username nvarchar(50), Name nvarchar(50), Surname nvarchar(50));
                CREATE TABLE dbo.User_Profiles (User_ID int, Name nvarchar(50), Surname nvarchar(50), AvatarUrl nvarchar(200));
                CREATE TABLE dbo.Products (ID int PRIMARY KEY, Owner_User_ID int, Manager_User_ID int NULL);
                CREATE TABLE dbo.ProductRoles (Id int PRIMARY KEY, IsActive bit);
                CREATE TABLE dbo.Product_Users (Product_ID int, User_ID int, IS_DELETED bit, RoleId int NULL, Status int NULL DEFAULT 1);
                CREATE TABLE dbo.ChatGroups (Id int PRIMARY KEY, ProductId int, CreatedBy int, IsGroup bit, IsActive bit,
                    Name nvarchar(100), PhotoUrl nvarchar(200));
                CREATE TABLE dbo.ChatGroupMembers (GroupId int, UserId int, IsAdmin bit, JoinedAt datetime, PRIMARY KEY(GroupId, UserId));
                CREATE TABLE dbo.ChatMessages (Id int IDENTITY PRIMARY KEY, GroupId int, UserId int, Message nvarchar(max), SentAt datetime,
                    CONSTRAINT RejectRollback CHECK (ISNULL(JSON_VALUE(Message, '$.activity.newName'), '') <> 'rollback'));
                INSERT dbo.Users
                VALUES (1,'owner','Owner','User'),(2,'member','Member','User'),(3,'newmember','New','Member'),
                    (4,'outsider','Outside','User');
                INSERT dbo.User_Profiles SELECT ID,Name,Surname,NULL FROM dbo.Users;
                INSERT dbo.Products VALUES (10,1,NULL),(20,4,NULL);
                INSERT dbo.Product_Users(Product_ID,User_ID,IS_DELETED) VALUES (10,1,0),(10,2,0),(10,3,0),(20,4,0);
                INSERT dbo.ChatGroups VALUES (10,10,1,1,1,'Original',NULL);
                INSERT dbo.ChatGroupMembers VALUES (10,1,1,GETDATE()),(10,2,0,GETDATE());
            ");
            await connection.ExecuteAsync("""
                ALTER TABLE dbo.Products ADD Status bit NULL CONSTRAINT DF_FixtureProducts_Status DEFAULT (1) WITH
                VALUES, Deleted_At datetime2(0) NULL
                """);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var access = new ProductAccessService(config);
            var hub = new ActivityHub();
            ChatController Create(int userId) => ChatServiceTestHost.Compose(
                config, hub, new RecordingNotificationDispatcher(), access, userId, userId == 1 ? "owner" : "member");
            var owner = Create(1);
            Assert.IsType<OkObjectResult>(await owner.UpdateGroupName(new UpdateGroupNameDto { GroupId = 10, Name = "Renamed" }));
            Assert.Equal("Renamed", await connection.ExecuteScalarAsync<string>("SELECT Name FROM dbo.ChatGroups WHERE Id=10"));
            Assert.IsType<OkObjectResult>(await owner.UpdateGroupName(new UpdateGroupNameDto { GroupId = 10, Name = "Renamed" }));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatMessages"));
            Assert.IsType<OkObjectResult>(await owner.UpdateGroupPhoto(new UpdateGroupPhotoDto { GroupId = 10, PhotoUrl = "/photo.png" }));
            Assert.IsType<OkObjectResult>(await owner.UpdateGroupPhoto(new UpdateGroupPhotoDto { GroupId = 10, PhotoUrl = null }));
            Assert.IsType<OkObjectResult>(await owner.AddMember(new AddMemberDto { GroupId = 10, UserId = 3 }));
            Assert.IsType<OkObjectResult>(await owner.AddMember(new AddMemberDto { GroupId = 10, UserId = 3 }));
            Assert.Equal(4, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatMessages"));
            Assert.Equal(
                1,
                await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatGroupMembers WHERE GroupId=10 AND UserId=3"));
            Assert.Contains(hub.Clients.Sent, item => item.Target == "group:group_10" && item.Method == "ReceiveMessage");
            Assert.Contains(hub.Clients.Sent, item => item.Target == "users:1,2,3" && item.Method == "ConversationListChanged");
            Assert.DoesNotContain(hub.Clients.Sent, item => item.Target.Contains("4"));
            var payload = Assert.IsType<ChatMessageResponseDto>(hub.Clients.Sent.First(item => item.Method == "ReceiveMessage").Args[0]);
            Assert.Equal(10, payload.groupId);
            Assert.Equal("1", payload.id);
            using var parsed = JsonDocument.Parse(payload.message);
            Assert.Equal("Owner User", parsed.RootElement.GetProperty("activity").GetProperty("actorName").GetString());
            var added = await connection.ExecuteScalarAsync<string>("SELECT Message FROM dbo.ChatMessages WHERE Id=4");
            using var memberActivity = JsonDocument.Parse(added);
            Assert.Equal("New Member", memberActivity.RootElement.GetProperty("activity").GetProperty("memberName").GetString());

            var concurrent = await Task.WhenAll(
                owner.UpdateGroupName(new UpdateGroupNameDto { GroupId = 10, Name = "Concurrent" }),
                owner.UpdateGroupName(new UpdateGroupNameDto { GroupId = 10, Name = "Concurrent" }));
            Assert.All(concurrent, result => Assert.IsType<OkObjectResult>(result));
            Assert.Equal(5, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatMessages"));
            var before = hub.Clients.Sent.Count;
            Assert.IsType<ForbidResult>(await Create(2).UpdateGroupName(new UpdateGroupNameDto { GroupId = 10, Name = "Unauthorized" }));
            Assert.IsType<BadRequestObjectResult>(await owner.AddMember(new AddMemberDto { GroupId = 10, UserId = 4 }));
            Assert.IsType<BadRequestObjectResult>(await owner.SendMessage(new SendMessageDto { GroupId = 10, Message = payload.message }));
            Assert.Equal(before, hub.Clients.Sent.Count);
            await Assert.ThrowsAsync<SqlException>(() => owner.UpdateGroupName(new UpdateGroupNameDto { GroupId = 10, Name = "rollback" }));
            Assert.Equal("Concurrent", await connection.ExecuteScalarAsync<string>("SELECT Name FROM dbo.ChatGroups WHERE Id=10"));
            Assert.Equal(5, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatMessages"));
            Assert.Equal(before, hub.Clients.Sent.Count);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }

    private sealed class ActivityHub : IHubContext<GeneralHub>, IRealtimeNotifier
    {
        public ActivityClients Clients { get; } = new();
        IHubClients IHubContext<GeneralHub>.Clients => Clients;
        IHubClients IRealtimeNotifier.Clients => Clients;
        public IGroupManager Groups { get; } = new NoopGroupManager();
    }

    private sealed class ActivityClients : IHubClients
    {
        public List<(string Target, string Method, object?[] Args)> Sent { get; } = new();
        private IClientProxy Proxy(string target) => new ActivityProxy(this, target);
        public IClientProxy Group(string name) => Proxy("group:" + name);
        public IClientProxy Users(IReadOnlyList<string> ids) => Proxy("users:" + string.Join(",", ids.OrderBy(id => id)));
        public IClientProxy All => Proxy("all");
        public IClientProxy AllExcept(IReadOnlyList<string> ids) => All;
        public IClientProxy Client(string id) => Proxy("client:" + id);
        public IClientProxy Clients(IReadOnlyList<string> ids) => All;
        public IClientProxy GroupExcept(string name, IReadOnlyList<string> ids) => Group(name);
        public IClientProxy Groups(IReadOnlyList<string> names) => All;
        public IClientProxy User(string id) => Users(new[] { id });
    }

    private sealed class ActivityProxy(ActivityClients clients, string target) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            clients.Sent.Add((target, method, args));
            return Task.CompletedTask;
        }
    }
}
