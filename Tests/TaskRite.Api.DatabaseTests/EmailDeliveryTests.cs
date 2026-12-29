using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class EmailDeliveryTests(TestDatabase test)
{
    private const string Kind = "invitation";
    private readonly SqlEmailDeliveryTracker _tracker = new(test.Configuration);
    private readonly int _entityId = Random.Shared.Next(1, int.MaxValue);

    [Fact]
    public async Task Parallel_requests_start_one_attempt()
    {
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _tracker.BeginAsync(Kind, _entityId)));
        Assert.Single(attempts, attempt => attempt.HasValue);
        Assert.Equal("pending", await _tracker.StatusAsync(Kind, _entityId));
        await _tracker.QueuedAsync(Kind, _entityId, attempts.Single(attempt => attempt.HasValue)!.Value);
        Assert.Equal("queued", await _tracker.StatusAsync(Kind, _entityId));
        await _tracker.FailedAsync(Kind, _entityId, Guid.NewGuid()); // an older attempt changes nothing
        Assert.Equal("queued", await _tracker.StatusAsync(Kind, _entityId));
    }

    [Fact]
    public async Task Requests_are_limited_per_minute_and_per_window()
    {
        Assert.NotNull(await _tracker.BeginAsync(Kind, _entityId));
        for (var request = 2; request <= 3; request++)
        {
            Assert.Null(await _tracker.BeginAsync(Kind, _entityId));
            await ShiftAsync("LastRequestedAtUtc", TimeSpan.FromMinutes(-2));
            Assert.NotNull(await _tracker.BeginAsync(Kind, _entityId));
        }
        await ShiftAsync("LastRequestedAtUtc", TimeSpan.FromMinutes(-2));
        Assert.Null(await _tracker.BeginAsync(Kind, _entityId));
        await ShiftAsync("WindowStartedAtUtc", TimeSpan.FromMinutes(-16));
        Assert.NotNull(await _tracker.BeginAsync(Kind, _entityId));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT RequestCount FROM dbo.EmailDeliveryAttempts WHERE Kind=@Kind AND EntityId=@_entityId", new { Kind, _entityId }));
    }

    [Fact]
    public async Task Parallel_workers_send_an_email_once()
    {
        var message = await StartAsync();
        var sent = 0;
        var gate = new TaskCompletionSource();
        var workers = Enumerable.Range(0, 6).Select(_ => _tracker.DeliverAsync(message, async () =>
        {
            Interlocked.Increment(ref sent);
            await gate.Task;
        })).ToList();
        var refused = new List<Task>();
        while (refused.Count < 5)
        {
            var finished = await Task.WhenAny(workers);
            workers.Remove(finished);
            refused.Add(finished);
        }
        Assert.All(refused, worker => Assert.IsType<InvalidOperationException>(worker.Exception?.InnerException));
        gate.SetResult();
        await workers.Single();
        await _tracker.DeliverAsync(message, () =>
        {
            sent++;
            return Task.CompletedTask;
        });
        Assert.Equal((1, "sent"), (sent, await _tracker.StatusAsync(Kind, _entityId)));
    }

    [Fact]
    public async Task Another_worker_takes_over_only_after_the_lease_expired()
    {
        var message = await StartAsync();
        var sent = 0;
        var hanging = new TaskCompletionSource();
        var first = _tracker.DeliverAsync(message, () => hanging.Task);
        while (await _tracker.StatusAsync(Kind, _entityId) != "sending")
            await Task.Delay(20);
        var lease = await test.Data.ScalarAsync<DateTime>("SELECT LeaseUntilUtc FROM dbo.EmailDeliveryAttempts WHERE Kind=@Kind AND EntityId=@_entityId", new { Kind, _entityId });
        Assert.InRange((lease - DateTime.UtcNow).TotalSeconds, 285, 301);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _tracker.DeliverAsync(message, CountAsync));
        await ShiftAsync("LeaseUntilUtc", TimeSpan.FromMinutes(-6));
        await _tracker.DeliverAsync(message, CountAsync);
        Assert.Equal((1, "sent"), (sent, await _tracker.StatusAsync(Kind, _entityId)));

        hanging.SetException(new IOException()); // the late failure does not hide the delivery
        await Assert.ThrowsAnyAsync<Exception>(() => first);
        Assert.Equal("sent", await _tracker.StatusAsync(Kind, _entityId));

        Task CountAsync()
        {
            sent++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_message_is_marked_processed_once()
    {
        var store = new ProcessedMessageStore(test.Configuration);
        var id = Guid.NewGuid();
        Assert.False(await store.HasProcessedAsync(id, "a", default));
        var marks = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.TryMarkProcessedAsync(id, "a", default)));
        Assert.Single(marks, marked => marked);
        Assert.True(await store.HasProcessedAsync(id, "a", default));
        Assert.True(await store.TryBeginEmailAttemptAsync(id, 0, default));
        Assert.False(await store.TryBeginEmailAttemptAsync(id, 0, default));
        Assert.False(await store.TryBeginEmailAttemptAsync(id, 1, default));
        await store.ConfirmEmailRejectionAsync(id, 0, default);
        Assert.True(await store.TryBeginEmailAttemptAsync(id, 1, default));
    }

    [Fact]
    public async Task Smtp_settings_are_read_from_the_newest_active_row()
    {
        var service = new EmailService(test.Configuration);
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendEmailAsync("a@example.test", "s", "b"));
        Assert.Contains("not found", missing.Message);
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name, Is_Active, Is_Deleted)
            VALUES ('127.0.0.1', 1, 'u', 'test', 0, 'from@example.test', 'TaskRite', 1, 0)
            """);
        try
        {
            // Nothing listens on that port: the settings were read and used.
            Assert.IsNotType<InvalidOperationException>(await Assert.ThrowsAnyAsync<Exception>(() => service.SendEmailAsync("a@example.test", "s", "b")));
        }
        finally
        {
            await test.Data.ExecuteAsync("DELETE FROM dbo.Smtp_Settings WHERE Port=1");
        }
    }

    private async Task<SendEmailMessage> StartAsync() => new()
    {
        To = "a@example.test",
        DeliveryKind = Kind,
        DeliveryEntityId = _entityId,
        DeliveryAttemptId = await _tracker.BeginAsync(Kind, _entityId)
    };

    private async Task ShiftAsync(string column, TimeSpan by)
    {
        var value = await test.Data.ScalarAsync<DateTime>($"SELECT {column} FROM dbo.EmailDeliveryAttempts WHERE Kind=@Kind AND EntityId=@_entityId", new { Kind, _entityId });
        await test.Data.ExecuteAsync($"UPDATE dbo.EmailDeliveryAttempts SET {column}=@value WHERE Kind=@Kind AND EntityId=@_entityId", new { value = value + by, Kind, _entityId });
    }
}
