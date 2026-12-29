using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class RabbitMqConsumerRetryTests
{
    [Fact]
    public async Task RealConsumerRetriesTransientFailureDeduplicatesPersistenceAndDeadLettersPermanentViolation()
    {
        var port = int.Parse(
            Environment.GetEnvironmentVariable("TASKRITE_TEST_RABBITMQ_PORT")
                ?? throw new InvalidOperationException("Owned test broker required"));
        await using var db = await AcceptanceDatabase.CreateAsync();
        await using var sql = new SqlConnection(db.Connection);
        var user = await sql.ExecuteScalarAsync<int>("""
            INSERT dbo.Users(Username,Password,Mail,Role_ID,Is_Active,Is_Delete,IsEmailVerified) OUTPUT INSERTED.ID
            VALUES('codefirst_rabbit',N'synthetic-not-a-credential','codefirst@fixture.invalid',1,1,0,1)
            """);
        Assert.True(user > 0);
        CountingDelivery? delivery = null;
        await using var host = await RuntimeHost.StartAsync(db, "RabbitMQ", new()
        {
            ["Messaging:RabbitMQ:HostName"] = "127.0.0.1",
            ["Messaging:RabbitMQ:Port"] = port.ToString(),
            ["Messaging:RabbitMQ:UserName"] = "taskrite-tests",
            ["Messaging:RabbitMQ:Password"] = "isolated-test-only",
            ["Messaging:InstancePrefix"] = "codefirst-" + Guid.NewGuid().ToString("N"),
            ["Messaging:RabbitMQ:MaxRetryCount"] = "2"
        }, configure: services =>
        {
            services.Replace(ServiceDescriptor.Singleton<INotificationDeliveryService>(sp =>
                delivery = new CountingDelivery(ActivatorUtilities.CreateInstance<NotificationDeliveryService>(sp))));
        });
        await host.WaitWorkersAsync();
        await RuntimeHost.Until(() => host.Consumers.All(c => c.IsConsumerActive));
        using var dispatchScope = host.App.Services.CreateScope();
        var dispatch = dispatchScope.ServiceProvider.GetRequiredService<INotificationDispatcher>();
        var message = new CreateNotificationMessage { UserIds = new[] { user }, Title = "codefirst-retry" };
        await dispatch.DispatchAsync(message);
        await RuntimeHost.Until(async () => await sql.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Messaging.ProcessedMessages
            WHERE MessageId=@MessageId AND MessageType='notification.create.v1'
            """, new { message.MessageId }) == 1);
        Assert.True(delivery!.Attempts >= 2);
        await dispatch.DispatchAsync(message);
        var barrier = message with { MessageId = Guid.NewGuid(), Title = "codefirst-barrier" };
        await dispatch.DispatchAsync(barrier);
        await RuntimeHost.Until(async () => await sql.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Messaging.ProcessedMessages
            WHERE MessageId=@MessageId AND MessageType='notification.create.v1'
            """, new { barrier.MessageId }) == 1);
        Assert.Equal(1, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Messages WHERE Title='codefirst-retry'"));
        var before = delivery.Attempts;
        await dispatch.DispatchAsync(message with { MessageId = Guid.NewGuid(), Title = new string('x', 10000) });
        var connection = host.App.Services.GetRequiredService<RabbitMqConnection>();
        using var channel = connection.GetConnection().CreateModel();
        var names = host.App.Services.GetRequiredService<MessagingQueueNames>();
        await RuntimeHost.Until(() => channel.QueueDeclarePassive(names.NotificationCreateDeadLetter).MessageCount == 1);
        Assert.Equal(before + 1, delivery.Attempts); // Permanent SQL contract error does not consume retry attempts.
    }

    private sealed class CountingDelivery(NotificationDeliveryService service) : INotificationDeliveryService
    {
        public int Attempts;

        public Task SendNotificationAsync(CreateNotificationMessage message, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref Attempts) == 1)
                throw new IOException("Synthetic transient transport failure");
            return service.SendNotificationAsync(message, ct);
        }
    }
}
