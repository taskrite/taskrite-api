using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Todos.Models;

namespace TaskRite.Api.Application.Todos;

public interface ITodoService
{
    Task<OperationResult<IReadOnlyCollection<TodoItemModel>>> ListAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<TodoItemModel>>> SearchAsync(string? term, int? limit, CancellationToken cancellationToken = default);
    Task<OperationResult<CreateTodoResult>> CreateAsync(CreateTodoRequestModel request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateAsync(int id, UpdateTodoRequestModel request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateContentAsync(int id, UpdateTodoContentRequestModel request, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<TodoSubTaskModel>>> ListSubTasksAsync(int todoId, CancellationToken cancellationToken = default);
    Task<OperationResult<CreateSubTaskResult>> CreateSubTaskAsync(int todoId, CreateSubTaskRequestModel request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateSubTaskAsync(int todoId, int subId, UpdateSubTaskRequestModel request, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteSubTaskAsync(int todoId, int subId, CancellationToken cancellationToken = default);
}

