using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Todos;
using TaskRite.Api.Application.Todos.Models;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Todos;

public sealed class TodoRealtimeNotifier : ITodoRealtimeNotifier
{
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<TodoRealtimeNotifier> _logger;

    public TodoRealtimeNotifier(IRealtimeNotifier realtime, ILogger<TodoRealtimeNotifier> logger)
    {
        _realtime = realtime;
        _logger = logger;
    }

    public Task TodoCreatedAsync(int userId, TodoItemModel todo, CancellationToken cancellationToken = default)
        => SendToUserAsync(userId, "TodoCreated", todo, cancellationToken);

    public Task TodoUpdatedAsync(int userId, TodoItemModel todo, CancellationToken cancellationToken = default)
        => SendToUserAsync(userId, "TodoUpdated", todo, cancellationToken);

    public Task TodoDeletedAsync(int userId, int todoId, CancellationToken cancellationToken = default)
        => SendToUserAsync(userId, "TodoDeleted", new { Id = todoId, TodoId = todoId }, cancellationToken);

    public Task SubTaskCreatedAsync(int userId, TodoSubTaskModel subTask, CancellationToken cancellationToken = default)
        => SendToUserAsync(userId, "TodoSubTaskAdded", subTask, cancellationToken);

    public Task SubTaskUpdatedAsync(int userId, TodoSubTaskModel subTask, CancellationToken cancellationToken = default)
        => SendToUserAsync(userId, "TodoSubTaskUpdated", subTask, cancellationToken);

    public Task SubTaskDeletedAsync(int userId, int todoId, int subTaskId, CancellationToken cancellationToken = default)
        => SendToUserAsync(userId, "TodoSubTaskDeleted", new { TodoId = todoId, SubId = subTaskId, SubTodoId = subTaskId }, cancellationToken);

    private async Task SendToUserAsync(int userId, string eventName, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await _realtime.Clients.User(userId.ToString()).SendAsync(eventName, payload, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Todo realtime notification failed. UserId={UserId}, EventName={EventName}", FailureCode.Of(ex), userId, eventName);
        }
    }
}
