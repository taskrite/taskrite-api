using System.Globalization;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Todos.Models;

namespace TaskRite.Api.Application.Todos;

public sealed class TodoService : ITodoService
{
    public const int MaxSearchTermLength = 200;
    public const int DefaultSearchLimit = 6;
    public const int MaxSearchLimit = 20;

    private const string DefaultStatus = "todo";
    private const string DefaultPriority = "medium";
    private const int MaxTitleLength = 100;
    private const int MaxDescriptionLength = 2500;
    private const int MaxTagsLength = 500;

    private readonly ICurrentUserService _currentUser;
    private readonly ITodoRepository _repository;
    private readonly ITodoRealtimeNotifier? _realtimeNotifier;

    public TodoService(ICurrentUserService currentUser, ITodoRepository repository, ITodoRealtimeNotifier? realtimeNotifier = null)
    {
        _currentUser = currentUser;
        _repository = repository;
        _realtimeNotifier = realtimeNotifier;
    }

    public async Task<OperationResult<IReadOnlyCollection<TodoItemModel>>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<TodoItemModel>>.Unauthorized();

        var todos = await _repository.ListAsync(_currentUser.UserId, cancellationToken);
        return OperationResult<IReadOnlyCollection<TodoItemModel>>.Success(todos);
    }

    public async Task<OperationResult<IReadOnlyCollection<TodoItemModel>>> SearchAsync(string? term, int? limit, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<TodoItemModel>>.Unauthorized();

        var normalized = term?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
            return OperationResult<IReadOnlyCollection<TodoItemModel>>.Success(Array.Empty<TodoItemModel>());
        if (normalized.Length > MaxSearchTermLength)
            return OperationResult<IReadOnlyCollection<TodoItemModel>>.Validation($"Search text can be at most {MaxSearchTermLength} characters.");

        var boundedLimit = Math.Clamp(limit ?? DefaultSearchLimit, 1, MaxSearchLimit);
        var todos = await _repository.SearchAsync(_currentUser.UserId, normalized, boundedLimit, cancellationToken);
        return OperationResult<IReadOnlyCollection<TodoItemModel>>.Success(todos);
    }

    public async Task<OperationResult<CreateTodoResult>> CreateAsync(CreateTodoRequestModel request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<CreateTodoResult>.Unauthorized();

        var validation = ValidateTodoContent(request?.Title, request?.Description, request?.Tags, titleRequiredMessage: "Todo title is required!");
        if (!validation.Succeeded)
            return validation.ToFailure<CreateTodoResult>();

        var dueDateResult = ParseDueDate(request?.DueDate);
        if (!dueDateResult.Succeeded)
            return OperationResult<CreateTodoResult>.Validation(dueDateResult.Message!);

        var status = TrimToNull(request?.Status) ?? DefaultStatus;
        if (!await _repository.IsValidStatusAsync(status, cancellationToken))
            return OperationResult<CreateTodoResult>.Validation($"Invalid status: '{request?.Status}'. Valid values: todo, in-progress, done");

        var profile = await _repository.GetUserProfileAsync(_currentUser.UserId, cancellationToken);
        var assignee = profile == null ? null : $"{profile.Name} {profile.Surname}".Trim();
        var id = await _repository.CreateAsync(_currentUser.UserId, NormalizeCreate(request!, status), profile?.Id, dueDateResult.Value, cancellationToken);
        var todo = await _repository.GetByIdAsync(id, _currentUser.UserId, cancellationToken);
        if (todo != null)
            await Notify(notifier => notifier.TodoCreatedAsync(_currentUser.UserId, todo, cancellationToken));

        return OperationResult<CreateTodoResult>.Success(new CreateTodoResult
        {
            Id = id,
            Assignee = string.IsNullOrWhiteSpace(assignee) ? null : assignee
        });
    }

    public async Task<OperationResult> UpdateAsync(int id, UpdateTodoRequestModel request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();

        var validation = ValidateTodoContent(request?.Title, request?.Description, request?.Tags, titleRequiredMessage: "Todo title is required!");
        if (!validation.Succeeded)
            return validation;

        var status = TrimToNull(request?.Status) ?? DefaultStatus;
        if (!await _repository.IsValidStatusAsync(status, cancellationToken))
            return OperationResult.Validation($"Invalid status: '{request?.Status}'. Valid values: todo, in-progress, done");

        var dueDateResult = ParseDueDate(request?.DueDate);
        if (!dueDateResult.Succeeded)
            return OperationResult.Validation(dueDateResult.Message!);

        var normalized = NormalizeUpdate(request!, status);
        var updated = await _repository.UpdateAsync(id, _currentUser.UserId, normalized, dueDateResult.Value, cancellationToken);
        if (!updated)
            return OperationResult.NotFound("Todo not found");

        var todo = await _repository.GetByIdAsync(id, _currentUser.UserId, cancellationToken);
        if (todo != null)
            await Notify(notifier => notifier.TodoUpdatedAsync(_currentUser.UserId, todo, cancellationToken));

        return OperationResult.Success();
    }

    public async Task<OperationResult> UpdateContentAsync(int id, UpdateTodoContentRequestModel request, CancellationToken cancellationToken = default)
    {
        if (id <= 0)
            return OperationResult.Validation("Invalid todo ID.");
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized("The user could not be verified.");

        var validation = ValidateTodoContent(request?.Title, request?.Description, tags: null, titleRequiredMessage: "Todo title is required.", sentenceEnd: ".");
        if (!validation.Succeeded)
            return validation;

        if (!await _repository.ExistsForUserAsync(id, _currentUser.UserId, cancellationToken))
            return OperationResult.NotFound("Todo not found.");

        var updated = await _repository.UpdateContentAsync(id, _currentUser.UserId, new UpdateTodoContentRequestModel
        {
            Title = request!.Title!.Trim(),
            Description = TrimToNull(request.Description)
        }, cancellationToken);

        if (!updated)
            return OperationResult.NotFound("Todo not found.");

        var todo = await _repository.GetByIdAsync(id, _currentUser.UserId, cancellationToken);
        if (todo != null)
            await Notify(notifier => notifier.TodoUpdatedAsync(_currentUser.UserId, todo, cancellationToken));

        return OperationResult.Success();
    }

    public async Task<OperationResult> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();

        var deleted = await _repository.DeleteAsync(id, _currentUser.UserId, cancellationToken);
        if (!deleted)
            return OperationResult.NotFound("Todo not found");

        await Notify(notifier => notifier.TodoDeletedAsync(_currentUser.UserId, id, cancellationToken));
        return OperationResult.Success();
    }

    public async Task<OperationResult<IReadOnlyCollection<TodoSubTaskModel>>> ListSubTasksAsync(int todoId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<TodoSubTaskModel>>.Unauthorized();

        var subtasks = await _repository.ListSubTasksAsync(todoId, _currentUser.UserId, cancellationToken);
        return OperationResult<IReadOnlyCollection<TodoSubTaskModel>>.Success(subtasks);
    }

    public async Task<OperationResult<CreateSubTaskResult>> CreateSubTaskAsync(int todoId, CreateSubTaskRequestModel request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<CreateSubTaskResult>.Unauthorized();
        if (string.IsNullOrWhiteSpace(request?.Title))
            return OperationResult<CreateSubTaskResult>.Validation("Subtask title is required!");

        var id = await _repository.CreateSubTaskAsync(todoId, _currentUser.UserId, request.Title.Trim(), cancellationToken);
        if (id <= 0)
            return OperationResult<CreateSubTaskResult>.NotFound("Todo not found");
        var subTask = await _repository.GetSubTaskAsync(todoId, id, _currentUser.UserId, cancellationToken);
        if (subTask != null)
            await Notify(notifier => notifier.SubTaskCreatedAsync(_currentUser.UserId, subTask, cancellationToken));

        return OperationResult<CreateSubTaskResult>.Success(new CreateSubTaskResult { Id = id });
    }

    public async Task<OperationResult> UpdateSubTaskAsync(int todoId, int subId, UpdateSubTaskRequestModel request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();

        var updated = await _repository.UpdateSubTaskAsync(todoId, subId, _currentUser.UserId, request.IsCompleted, cancellationToken);
        if (!updated)
            return OperationResult.NotFound("Subtask not found");

        var subTask = await _repository.GetSubTaskAsync(todoId, subId, _currentUser.UserId, cancellationToken);
        if (subTask != null)
            await Notify(notifier => notifier.SubTaskUpdatedAsync(_currentUser.UserId, subTask, cancellationToken));

        return OperationResult.Success();
    }

    public async Task<OperationResult> DeleteSubTaskAsync(int todoId, int subId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();

        var deleted = await _repository.DeleteSubTaskAsync(todoId, subId, _currentUser.UserId, cancellationToken);
        if (!deleted)
            return OperationResult.NotFound("Subtask not found");

        await Notify(notifier => notifier.SubTaskDeletedAsync(_currentUser.UserId, todoId, subId, cancellationToken));
        return OperationResult.Success();
    }

    private Task Notify(Func<ITodoRealtimeNotifier, Task> send) => _realtimeNotifier is null ? Task.CompletedTask : send(_realtimeNotifier);

    private static string? TrimToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static OperationResult ValidateTodoContent(string? title, string? description, string? tags, string titleRequiredMessage, string sentenceEnd = "")
    {
        if (string.IsNullOrWhiteSpace(title))
            return OperationResult.Validation(titleRequiredMessage);

        if (title.Trim().Length > MaxTitleLength)
            return OperationResult.Validation($"Todo title can be at most {MaxTitleLength} characters{sentenceEnd}");
        if (!string.IsNullOrWhiteSpace(description) && description.Trim().Length > MaxDescriptionLength)
            return OperationResult.Validation($"Description can be at most {MaxDescriptionLength} characters{sentenceEnd}");
        if (!string.IsNullOrWhiteSpace(tags) && tags.Trim().Length > MaxTagsLength)
            return OperationResult.Validation($"Tags can be at most {MaxTagsLength} characters");

        return OperationResult.Success();
    }

    private static OperationResult<DateTime?> ParseDueDate(string? dueDate)
    {
        if (string.IsNullOrWhiteSpace(dueDate))
            return OperationResult<DateTime?>.Success(null);

        return DateTime.TryParseExact(dueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? OperationResult<DateTime?>.Success(parsed)
            : OperationResult<DateTime?>.Validation("Invalid date format. Expected format: yyyy-MM-dd");
    }

    private static CreateTodoRequestModel NormalizeCreate(CreateTodoRequestModel request, string status)
    {
        return new CreateTodoRequestModel
        {
            Title = request.Title!.Trim(),
            Description = TrimToNull(request.Description),
            Priority = request.Priority ?? DefaultPriority,
            Status = status,
            Tags = TrimToNull(request.Tags)
        };
    }

    private static UpdateTodoRequestModel NormalizeUpdate(UpdateTodoRequestModel request, string status)
    {
        return new UpdateTodoRequestModel
        {
            Title = request.Title!.Trim(),
            Description = TrimToNull(request.Description),
            Priority = request.Priority ?? DefaultPriority,
            Status = status,
            Tags = TrimToNull(request.Tags)
        };
    }
}
