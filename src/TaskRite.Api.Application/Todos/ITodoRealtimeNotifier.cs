using TaskRite.Api.Application.Todos.Models;

namespace TaskRite.Api.Application.Todos;

public interface ITodoRealtimeNotifier
{
    Task TodoCreatedAsync(int userId, TodoItemModel todo, CancellationToken cancellationToken = default);
    Task TodoUpdatedAsync(int userId, TodoItemModel todo, CancellationToken cancellationToken = default);
    Task TodoDeletedAsync(int userId, int todoId, CancellationToken cancellationToken = default);
    Task SubTaskCreatedAsync(int userId, TodoSubTaskModel subTask, CancellationToken cancellationToken = default);
    Task SubTaskUpdatedAsync(int userId, TodoSubTaskModel subTask, CancellationToken cancellationToken = default);
    Task SubTaskDeletedAsync(int userId, int todoId, int subTaskId, CancellationToken cancellationToken = default);
}
