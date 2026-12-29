using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Application.Todos;
using TaskRite.Api.Application.Todos.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class TodosController : ControllerBase
{
    private readonly ITodoService _todoService;

    public TodosController(ITodoService todoService)
    {
        _todoService = todoService;
    }

    [HttpGet]
    public async Task<IActionResult> GetTodos([FromQuery] string? search = null, [FromQuery] int? limit = null)
    {
        // Global search sends ?search=&limit= and gets a bounded, owner-bound projection instead of the full list.
        var result = search is null
            ? await _todoService.ListAsync(HttpContext.RequestAborted)
            : await _todoService.SearchAsync(search, limit, HttpContext.RequestAborted);
        if (!result.Succeeded)
            return ToErrorResult(result, "Could not load todos");

        return Ok(result.Value!.Select(ToTodoResponseDto));
    }

    [HttpPost]
    public async Task<IActionResult> CreateTodo([FromBody] CreateTodoRequest request)
    {
        var result = await _todoService.CreateAsync(new CreateTodoRequestModel
        {
            Title = request?.Title,
            Description = request?.Description,
            Priority = request?.Priority,
            Status = request?.Status,
            DueDate = request?.DueDate,
            Tags = request?.Tags
        });

        if (!result.Succeeded)
            return ToErrorResult(result, "Could not create the todo");

        return Ok(new CreateTaskResponseDto
        {
            id = result.Value!.Id,
            assignee = result.Value.Assignee ?? string.Empty,
            message = "Todo created"
        });
    }

    [HttpPut("{id:int}/content")]
    public async Task<IActionResult> UpdateTodoContent(int id, [FromBody] UpdateTodoContentRequest request)
    {
        var result = await _todoService.UpdateContentAsync(id, new UpdateTodoContentRequestModel
        {
            Title = request?.Title,
            Description = request?.Description
        });

        if (!result.Succeeded)
            return ToErrorResult(result, "Could not update the todo");

        return Ok(new
        {
            success = true,
            message = "Todo updated."
        });
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateTodo(int id, [FromBody] UpdateTodoRequest request)
    {
        var result = await _todoService.UpdateAsync(id, new UpdateTodoRequestModel
        {
            Title = request?.Title,
            Description = request?.Description,
            Priority = request?.Priority,
            Status = request?.Status,
            DueDate = request?.DueDate,
            Tags = request?.Tags
        });

        if (!result.Succeeded)
            return ToErrorResult(result, "Could not update the todo");

        return Done("Todo updated");
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteTodo(int id)
    {
        var result = await _todoService.DeleteAsync(id);
        if (!result.Succeeded)
            return ToErrorResult(result, "Could not delete the todo");

        return Done("Todo deleted");
    }

    [HttpGet("{todoId}/subtasks")]
    public async Task<IActionResult> GetSubTasks(int todoId)
    {
        var result = await _todoService.ListSubTasksAsync(todoId, HttpContext.RequestAborted);
        if (!result.Succeeded)
            return ToErrorResult(result, "Could not load subtasks");

        return Ok(result.Value!.Select(ToTodoItemDto));
    }

    [HttpPost("{todoId}/subtasks")]
    public async Task<IActionResult> CreateSubTask(int todoId, [FromBody] CreateSubTaskRequest request)
    {
        var result = await _todoService.CreateSubTaskAsync(todoId, new CreateSubTaskRequestModel
        {
            Title = request?.Title
        });

        if (!result.Succeeded)
            return ToErrorResult(result, "Could not create the subtask");

        return Ok(new CreateSubTaskResponseDto
        {
            id = result.Value!.Id,
            message = "Subtask created"
        });
    }

    [HttpPut("{todoId}/subtasks/{subId}")]
    public async Task<IActionResult> UpdateSubTask(int todoId, int subId, [FromBody] UpdateSubTodoTaskRequest request)
    {
        var result = await _todoService.UpdateSubTaskAsync(todoId, subId, new UpdateSubTaskRequestModel
        {
            IsCompleted = request.IsCompleted
        });

        if (!result.Succeeded)
            return ToErrorResult(result, "Could not update the subtask");

        return Done("Subtask updated");
    }

    [HttpDelete("{todoId}/subtasks/{subId}")]
    public async Task<IActionResult> DeleteSubTask(int todoId, int subId)
    {
        var result = await _todoService.DeleteSubTaskAsync(todoId, subId);
        if (!result.Succeeded)
            return ToErrorResult(result, "Could not delete the subtask");

        return Done("Subtask deleted");
    }

    private IActionResult ToErrorResult(OperationResult result, string fallbackMessage)
        => ToErrorResult(result.ErrorType, result.Message, fallbackMessage);

    private IActionResult ToErrorResult<T>(OperationResult<T> result, string fallbackMessage)
        => ToErrorResult(result.ErrorType, result.Message, fallbackMessage);

    private IActionResult ToErrorResult(OperationErrorType errorType, string? message, string fallbackMessage)
    {
        var error = new ApiErrorMessageDto { message = message ?? fallbackMessage };
        return errorType switch
        {
            OperationErrorType.Validation => BadRequest(error),
            OperationErrorType.Unauthorized => Unauthorized(error),
            OperationErrorType.NotFound => NotFound(error),
            _ => StatusCode(StatusCodes.Status500InternalServerError, new ErrorResponseDto { Message = fallbackMessage })
        };
    }

    private OkObjectResult Done(string message) => Ok(new SuccessResponseDto { Message = message, Success = true });

    private static TodoResponseDto ToTodoResponseDto(TodoItemModel todo)
    {
        return new TodoResponseDto
        {
            id = todo.Id,
            userId = todo.UserId,
            title = todo.Title,
            description = todo.Description,
            priority = todo.Priority,
            status = todo.Status,
            dueDate = todo.DueDate?.ToString("yyyy-MM-dd"),
            tags = todo.Tags,
            assignee = todo.Assignee,
            createdAt = todo.CreatedAt,
            updatedAt = todo.UpdatedAt,
            completedAt = todo.CompletedAt?.ToString("yyyy-MM-dd HH:mm:ss"),
            checklistTotal = todo.ChecklistTotal,
            checklistCompleted = todo.ChecklistCompleted
        };
    }

    private static TodoItemDto ToTodoItemDto(TodoSubTaskModel subTask)
    {
        return new TodoItemDto
        {
            Id = subTask.Id,
            TodoId = subTask.TodoId,
            Title = subTask.Title,
            IsCompleted = subTask.IsCompleted,
            CreatedAt = subTask.CreatedAt
        };
    }
}
