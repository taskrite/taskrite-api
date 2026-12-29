using System.Data;
using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>
/// Tells a task's watchers (migration 0072) that someone else commented on it or moved it to another column.
/// Runs after the change has committed and never fails the request that caused it: the comment or move is
/// already saved, so a delivery problem is only logged.
/// </summary>
public static class TaskWatcherNotifications
{
    public const string CommentKind = "task-watch-comment";
    public const string MovedKind = "task-watch-moved";

    /// <summary>The actor never notifies themself, and each watcher is told once.</summary>
    public static IReadOnlyList<int> Recipients(int actorId, IEnumerable<int> watcherIds) =>
        watcherIds.Where(id => id > 0 && id != actorId).Distinct().ToArray();

    public static async Task NotifyAsync(DbConnection connection, INotificationDispatcher? dispatcher, ILogger logger,
        int taskId, int actorId, string kind)
    {
        if (dispatcher == null)
            return;
        // Task.WhenAny never throws; the outcome is read from the task instead, so nothing escapes to the caller.
        var work = NotifyCoreAsync(connection, dispatcher, logger, taskId, actorId, kind);
        await Task.WhenAny(work);
        if (work.IsFaulted)
            logger.LogWarning("FailureType={FailureType} Watcher notification failed for task {TaskId}.",
                FailureCode.Of(work.Exception!.GetBaseException()), taskId);
    }

    private static async Task NotifyCoreAsync(DbConnection connection, INotificationDispatcher dispatcher, ILogger logger, int taskId, int actorId, string kind)
    {
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync();
        // Re-read the task after commit: the title and product come from the database, never from the client.
        var task = await connection.QuerySingleOrDefaultAsync<WatchedTaskRow>(
            "SELECT ProductId, Title FROM dbo.Tasks WHERE Id = @taskId AND IsDeleted = 0", new { taskId });
        if (task == null)
            return;
        var watcherIds = await connection.QueryAsync<int>("SELECT UserId FROM dbo.TaskWatchers WHERE TaskId = @taskId", new { taskId });
        var content = PersonalWorkNotifications.AssignmentContent(task.Title);
        foreach (var userId in Recipients(actorId, watcherIds))
        {
            // A watcher who has since lost access to the product is skipped (delivery checks it again).
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId))
                continue;
            // One failed delivery must not cost the other watchers theirs.
            var send = dispatcher.DispatchAsync(new CreateNotificationMessage
            {
                ProductId = 0,
                UserIds = new[] { userId },
                Icon = kind,
                Title = kind == CommentKind ? "New comment on a task you watch" : "A task you watch was moved",
                Content = content,
                Category = "notification",
                ActionUrl = PersonalWorkNotifications.TaskUrl(task.ProductId, taskId)
            });
            await Task.WhenAny(send);
            if (send.IsFaulted)
                logger.LogWarning("FailureType={FailureType} Watcher notification dispatch failed for task {TaskId}.",
                    FailureCode.Of(send.Exception!.GetBaseException()), taskId);
        }
    }

    private sealed class WatchedTaskRow
    {
        public int ProductId { get; set; }
        public string? Title { get; set; }
    }
}
