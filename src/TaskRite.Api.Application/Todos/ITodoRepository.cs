using TaskRite.Api.Application.Todos.Models;

namespace TaskRite.Api.Application.Todos;

public interface ITodoRepository
{
    Task<IReadOnlyCollection<TodoItemModel>> ListAsync(int userId, CancellationToken cancellationToken = default);
    /// <summary>Owner-bound, bounded search projection used by global search (title, description, tags).</summary>
    Task<IReadOnlyCollection<TodoItemModel>> SearchAsync(int userId, string term, int limit, CancellationToken cancellationToken = default);
    Task<TodoItemModel?> GetByIdAsync(int id, int userId, CancellationToken cancellationToken = default);
    Task<TodoAssigneeProfile?> GetUserProfileAsync(int userId, CancellationToken cancellationToken = default);
    Task<int> CreateAsync(int userId, CreateTodoRequestModel request, int? assigneeProfileId, DateTime? dueDate, CancellationToken cancellationToken = default);
    Task<bool> ExistsForUserAsync(int id, int userId, CancellationToken cancellationToken = default);
    Task<bool> IsValidStatusAsync(string status, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(int id, int userId, UpdateTodoRequestModel request, DateTime? dueDate, CancellationToken cancellationToken = default);
    Task<bool> UpdateContentAsync(int id, int userId, UpdateTodoContentRequestModel request, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(int id, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<TodoSubTaskModel>> ListSubTasksAsync(int todoId, int userId, CancellationToken cancellationToken = default);
    Task<TodoSubTaskModel?> GetSubTaskAsync(int todoId, int subId, int userId, CancellationToken cancellationToken = default);
    Task<int> CreateSubTaskAsync(int todoId, int userId, string title, CancellationToken cancellationToken = default);
    Task<bool> UpdateSubTaskAsync(int todoId, int subId, int userId, bool isCompleted, CancellationToken cancellationToken = default);
    Task<bool> DeleteSubTaskAsync(int todoId, int subId, int userId, CancellationToken cancellationToken = default);
}

