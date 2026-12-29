using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskWatcherRulesTests
{
    [Fact]
    public void The_actor_is_never_notified_about_their_own_change()
        => Assert.Equal(new[] { 4, 9 }, TaskWatcherNotifications.Recipients(7, new[] { 4, 7, 9 }));

    [Fact]
    public void Each_watcher_is_notified_once_and_invalid_ids_are_dropped()
        => Assert.Equal(new[] { 4 }, TaskWatcherNotifications.Recipients(7, new[] { 4, 4, 0, -2 }));

    [Fact]
    public async Task Without_a_dispatcher_nothing_is_sent_and_nothing_throws()
        => await TaskWatcherNotifications.NotifyAsync(null!, null, NullLogger.Instance, 5, 7, TaskWatcherNotifications.CommentKind);

    [Fact]
    public async Task A_delivery_failure_never_escapes_to_the_request_that_caused_it()
    {
        // The connection string points nowhere, so the work faults; the call must still complete normally.
        await using var connection = new SqlConnection("Server=127.0.0.1,1;Database=none;Connect Timeout=1;Encrypt=false");
        await TaskWatcherNotifications.NotifyAsync(connection, new RecordingDispatcher(), NullLogger.Instance, 5, 7, TaskWatcherNotifications.MovedKind);
    }

    [Fact]
    public void Watcher_notifications_link_into_the_product_so_delivery_checks_access()
        => Assert.True(NotificationRecipientAccess.RequiresProduct(TaskWatcherNotifications.CommentKind, "/crm/products/3/tasks/5"));

    [Fact]
    public void Migration_keys_watchers_by_task_and_user()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "database", "migrations", "0072_task_watchers.sql");
            if (!File.Exists(path))
                continue;
            var sql = File.ReadAllText(path);
            Assert.Contains("CONSTRAINT PK_TaskWatchers PRIMARY KEY (TaskId, UserId)", sql);
            Assert.Contains("IF OBJECT_ID(N'dbo.TaskWatchers', N'U') IS NULL", sql);
            return;
        }
        Assert.Fail("0072_task_watchers.sql not found");
    }

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        public List<CreateNotificationMessage> Sent { get; } = new();

        public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
