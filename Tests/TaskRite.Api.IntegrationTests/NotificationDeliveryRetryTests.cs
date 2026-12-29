using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class NotificationDeliveryRetryTests
{
    [Fact]
    public async Task ConcurrentDirectRetryCreatesOneInboxRowPerRecipientAndPushFailureDoesNotReinsert()
    {
        await using var db = await InboxDatabase.Create();
        var hub = new InboxHub();
        var service = db.Service(hub);
        var dispatcher = new DirectNotificationDispatcher(service, NullLogger<DirectNotificationDispatcher>.Instance);
        var message = new CreateNotificationMessage { UserIds = new[] { 1, 2, 1 }, Title = "synthetic", Content = "owned fixture" };
        await Task.WhenAll(dispatcher.DispatchAsync(message), dispatcher.DispatchAsync(message));
        await using var sql = new SqlConnection(db.Connection);
        Assert.Equal(2, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages"));
        Assert.Equal(2, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messaging.ProcessedMessages"));
        Assert.Equal(2, hub.Pushes);
        hub.Fail = true;
        var next = message with { MessageId = Guid.NewGuid() };
        await dispatcher.DispatchAsync(next);
        await dispatcher.DispatchAsync(next);
        Assert.Equal(4, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages"));
        Assert.Equal(4, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messaging.ProcessedMessages"));
    }

    [Fact]
    public async Task PersistenceFailurePropagatesAndRollsBackAllRecipientsThenSameEnvelopeRetries()
    {
        await using var db = await InboxDatabase.Create();
        var service = db.Service(new InboxHub());
        await using var sql = new SqlConnection(db.Connection);
        await sql.ExecuteAsync("DELETE dbo.Users WHERE ID=2");
        var message = new CreateNotificationMessage { UserIds = new[] { 1, 2 }, Title = "synthetic" };
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => service.SendNotificationAsync(message));
        Assert.True(error.IsPermanent);
        Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages"));
        Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Messaging.ProcessedMessages"));
        await sql.ExecuteAsync("INSERT dbo.Users VALUES(2)");
        await service.SendNotificationAsync(message);
        await service.SendNotificationAsync(message);
        Assert.Equal(2, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages"));
    }

    [Fact]
    public async Task MissingReceiptCapabilityFailsWithoutDDLOrFalseDeliverySuccess()
    {
        await using var db = await InboxDatabase.Create();
        var service = db.Service(new InboxHub());
        await using var sql = new SqlConnection(db.Connection);
        await sql.ExecuteAsync("DROP TABLE Messaging.ProcessedMessages");
        await Assert.ThrowsAsync<SqlException>(() => service.SendNotificationAsync(new CreateNotificationMessage
        {
            UserIds = new[] { 1 },
            Title = "synthetic"
        }));
        Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages"));
        Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.tables WHERE name='ProcessedMessages'"));
    }
}

internal sealed class InboxDatabase : IAsyncDisposable
{
    private static string Master => DockerTestEnvironment.MasterConnection;
    private readonly string name = "TaskRite_CodeFirstW1_" + Guid.NewGuid().ToString("N") + "_Test";
    public string Connection => new SqlConnectionStringBuilder(Master) { InitialCatalog = name }.ConnectionString;

    public NotificationDeliveryService Service(InboxHub hub)
        => new(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = Connection })
                .Build(),
            new GeneralHubRealtimeNotifier(hub),
            NullLogger<NotificationDeliveryService>.Instance);

    public static async Task<InboxDatabase> Create()
    {
        var db = new InboxDatabase();
        await using var master = new SqlConnection(Master);
        await master.ExecuteAsync($"CREATE DATABASE [{db.name}]");
        try
        {
            await using var sql = new SqlConnection(db.Connection);
            await sql.ExecuteAsync("CREATE SCHEMA Messaging");
            await sql.ExecuteAsync("""
                CREATE TABLE dbo.Users(ID int NOT NULL PRIMARY KEY); INSERT dbo.Users VALUES(1),(2);
                CREATE TABLE dbo.Messages(Message_ID int IDENTITY PRIMARY KEY,User_ID int NOT NULL REFERENCES dbo.Users(ID),
                    Title nvarchar(200) NOT NULL,Content nvarchar(max) NOT NULL,Category nvarchar(50) NOT NULL,
                        Action_URL nvarchar(500) NULL,
                    Icon nvarchar(50) NULL,SupportTicketId int NULL,Created_Date datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
                CREATE TABLE Messaging.ProcessedMessages(MessageId uniqueidentifier NOT NULL,MessageType nvarchar(150) NOT NULL,
                    ProcessedAtUtc datetime2 NOT NULL,CONSTRAINT PK_ProcessedMessages PRIMARY KEY(MessageId,MessageType));
                """);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!Regex.IsMatch(name, "^TaskRite_CodeFirstW1_[a-f0-9]{32}_Test$"))
            throw new InvalidOperationException("Unowned catalog");
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection(Master);
        await master.ExecuteAsync($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
    }
}

internal sealed class InboxHub : IHubContext<GeneralHub>, IHubClients, IClientProxy
{
    public bool Fail;
    public int Pushes;
    IHubClients IHubContext<GeneralHub>.Clients => this;
    IGroupManager IHubContext<GeneralHub>.Groups => throw new NotSupportedException();
    public IClientProxy All => this;
    public IClientProxy AllExcept(IReadOnlyList<string> _) => this;
    public IClientProxy Client(string _) => this;
    public IClientProxy Clients(IReadOnlyList<string> _) => this;
    public IClientProxy Group(string _) => this;
    public IClientProxy GroupExcept(string _, IReadOnlyList<string> __) => this;
    public IClientProxy Groups(IReadOnlyList<string> _) => this;
    public IClientProxy User(string _) => this;
    public IClientProxy Users(IReadOnlyList<string> _) => this;

    public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
    {
        if (Fail)
            throw new IOException("Synthetic push failure");
        Interlocked.Increment(ref Pushes);
        return Task.CompletedTask;
    }
}
