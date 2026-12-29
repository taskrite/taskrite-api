using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Controllers;

[ApiController]
[TypeFilter(typeof(TaskConcurrencyCapabilityFilter))]
[Route("api/[controller]")]
[Authorize]
public sealed class TasksController : ControllerBase
{
    private readonly ITaskCommentService _taskCommentService;
    private readonly ITaskNoteService _taskNoteService;
    private readonly ITaskSubTaskService _taskSubTaskService;
    private readonly ITaskHistoryService _taskHistoryService;
    private readonly ITaskMetadataService _taskMetadataService;
    private readonly ITaskSprintQueryService _taskSprintQueryService;
    private readonly ITaskSprintCommandService _taskSprintCommandService;
    private readonly ITaskDetailQueryService _taskDetailQueryService;
    private readonly ITaskListQueryService _taskListQueryService;
    private readonly ITaskSprintAssignmentService _taskSprintAssignmentService;
    private readonly ITaskFieldMutationService _taskFieldMutationService;
    private readonly ITaskAttachmentService _taskAttachmentService;
    private readonly ITaskCommandService _taskCommandService;
    private readonly ITaskDevelopmentService _taskDevelopmentService;

    public TasksController(
        ITaskCommentService taskCommentService,
        ITaskNoteService taskNoteService,
        ITaskSubTaskService taskSubTaskService,
        ITaskHistoryService taskHistoryService,
        ITaskMetadataService taskMetadataService,
        ITaskSprintQueryService taskSprintQueryService,
        ITaskSprintCommandService taskSprintCommandService,
        ITaskDetailQueryService taskDetailQueryService,
        ITaskListQueryService taskListQueryService,
        ITaskSprintAssignmentService taskSprintAssignmentService,
        ITaskFieldMutationService taskFieldMutationService,
        ITaskAttachmentService taskAttachmentService,
        ITaskCommandService taskCommandService,
        ITaskDevelopmentService taskDevelopmentService)
    {
        _taskCommentService = taskCommentService;
        _taskNoteService = taskNoteService;
        _taskSubTaskService = taskSubTaskService;
        _taskHistoryService = taskHistoryService;
        _taskMetadataService = taskMetadataService;
        _taskSprintQueryService = taskSprintQueryService;
        _taskSprintCommandService = taskSprintCommandService;
        _taskDetailQueryService = taskDetailQueryService;
        _taskListQueryService = taskListQueryService;
        _taskSprintAssignmentService = taskSprintAssignmentService;
        _taskFieldMutationService = taskFieldMutationService;
        _taskAttachmentService = taskAttachmentService;
        _taskCommandService = taskCommandService;
        _taskDevelopmentService = taskDevelopmentService;
    }

    [HttpGet("assignees")]
    public async Task<IActionResult> GetAssignableAssignees([FromQuery] int productId)
    {
        var result = await _taskMetadataService.GetAssignableAssigneesAsync(productId, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not load assignees");
    }

    [HttpGet]
    public async Task<IActionResult> GetTasks([FromQuery] int productId, [FromQuery] bool currentSprintOnly = false)
    {
        var result = await _taskListQueryService.GetTasksAsync(productId, currentSprintOnly, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not load tasks");
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] int productId, [FromQuery] bool currentSprintOnly = false,
        [FromQuery] int? sprintId = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 100, CancellationToken cancellationToken = default)
    {
        var result = await _taskListQueryService.GetSummaryAsync(productId, currentSprintOnly, sprintId, page, pageSize, User.GetUserId(), cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpGet("search")]
    public async Task<IActionResult> SearchTasks([FromQuery] int productId, [FromQuery] string query, [FromQuery] int limit = 8)
    {
        var result = await _taskListQueryService.SearchTasksAsync(productId, query, limit, User.GetUserId());
        return result.Succeeded ? Ok(result.Value) : ToTaskOperationErrorResult(result, "Task search failed");
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetTask(int id)
    {
        var result = await _taskDetailQueryService.GetTaskAsync(id, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not load the task");
    }

    [HttpGet("sprints")]
    public async Task<IActionResult> GetSprints([FromQuery] int productId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var result = await _taskSprintQueryService.GetSprintsAsync(productId, page, pageSize, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not load sprints");
    }

    [HttpPost("sprints")]
    public async Task<IActionResult> CreateSprint([FromBody] CreateSprintRequest request)
    {
        var result = await _taskSprintCommandService.CreateSprintAsync(request, User.GetUserId());
        return result.Succeeded
            ? Ok(new CreateSubTaskResponseDto { id = result.Value!.Id, message = result.Value.Message })
            : ToTaskOperationErrorResult(result, "Could not create the sprint");
    }

    [HttpPost("sprints/{sprintId}/activate")]
    public async Task<IActionResult> ActivateSprint(int sprintId)
    {
        var result = await _taskSprintCommandService.ActivateSprintAsync(sprintId, User.GetUserId());
        return result.Succeeded
            ? Ok(new SuccessResponseDto { Message = result.Message ?? "Sprint activated", Success = true })
            : ToTaskOperationErrorResult(result, "Could not activate the sprint");
    }

    [HttpPost("sprints/{sprintId}/complete")]
    public async Task<IActionResult> CompleteSprint(int sprintId, [FromBody] CompleteSprintRequest? request = null)
    {
        var result = await _taskSprintCommandService.CompleteSprintAsync(sprintId, request, User.GetUserId());
        return result.Succeeded
            ? Ok(new SuccessResponseDto { Message = result.Message ?? "Sprint completed", Success = true })
            : ToTaskOperationErrorResult(result, "Could not complete the sprint");
    }

    [HttpPost]
    public async Task<IActionResult> CreateTask([FromBody] CreateTaskRequest request)
    {
        var result = await _taskCommandService.CreateTaskAsync(request, User.GetUserId());
        return result.Succeeded
            ? StatusCode(201, result.Value)
            : ToTaskOperationErrorResult(result, "Could not create the task");
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateTask(int id, [FromBody] UpdateTaskRequest request)
    {
        var result = await _taskCommandService.UpdateTaskAsync(id, request, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not update the task");
    }

    /// <summary>Persist manual order of a board column ("board") or a planner section page ("backlog").</summary>
    [HttpPut("order")]
    public async Task<IActionResult> ReorderTasks([FromBody] ReorderTasksRequest? request, [FromServices] ITaskOrderingService orderingService, CancellationToken cancellationToken)
    {
        var result = await orderingService.ReorderAsync(User.GetUserId(), request, cancellationToken);
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not save the task order");
    }

    [HttpGet("by-sprint")]
    public async Task<IActionResult> GetTasksBySprint([FromQuery] int sprintId, [FromQuery] int productId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var result = await _taskListQueryService.GetTasksBySprintAsync(sprintId, productId, page, pageSize, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not load sprint tasks");
    }

    [HttpPut("{id:int}/column")]
    public async Task<IActionResult> UpdateTaskColumn(int id, [FromBody] UpdateTaskColumnRequest? request)
    {
        var result = await _taskFieldMutationService.UpdateColumnAsync(id, User.GetUserId(), request);
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not update the task column");
    }

    [HttpPut("{id:int}/assignee")]
    public async Task<IActionResult> UpdateTaskAssignee(int id, [FromBody] UpdateTaskAssigneeRequest? request)
    {
        var result = await _taskFieldMutationService.UpdateAssigneeAsync(id, User.GetUserId(), request);
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not update the task assignee");
    }

    [HttpPut("{taskId}/sprints")]
    public async Task<IActionResult> UpdateTaskSprints(int taskId, [FromBody] UpdateTaskSprintsRequest request)
    {
        var result = await _taskSprintAssignmentService.UpdateTaskSprintsAsync(taskId, User.GetUserId(), request);
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not update sprint memberships");
    }

    [HttpPut("{taskId}/sprint")]
    public async Task<IActionResult> UpdateTaskSprint(int taskId, [FromBody] UpdateTaskSprintRequest request)
    {
        var result = await _taskSprintAssignmentService.UpdateTaskSprintAsync(taskId, User.GetUserId(), request);
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not update sprint memberships");
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteTask(int id, [FromHeader(Name = "If-Match")] string? expectedRevision = null)
    {
        var result = await _taskCommandService.DeleteTaskAsync(id, User.GetUserId(), UnquoteRevision(expectedRevision));
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not delete the task");
    }

    [HttpPost("{taskId}/comments")]
    public async Task<IActionResult> AddComment(int taskId, [FromBody] AddCommentRequest request)
    {
        var result = await _taskCommentService.AddCommentAsync(taskId, User.GetUserId(), request);
        if (!result.Succeeded)
        {
            return ToTaskOperationErrorResult(result, "The comment operation could not be completed");
        }

        return StatusCode(201, new
        {
            id = result.Value!.Id,
            author = result.Value.Author,
            authorId = result.Value.AuthorId,
            authorType = result.Value.AuthorType,
            authorUserId = result.Value.AuthorUserId,
            text = result.Value.Text,
            createdAt = result.Value.CreatedAt,
            avatarUrl = result.Value.AvatarUrl,
            profileImageUrl = result.Value.ProfileImageUrl
        });
    }

    [HttpDelete("{taskId}/comments/{commentId}")]
    public async Task<IActionResult> DeleteComment(int taskId, int commentId)
    {
        var result = await _taskCommentService.DeleteCommentAsync(taskId, commentId, User.GetUserId());
        if (!result.Succeeded)
        {
            return ToTaskOperationErrorResult(result, "The comment operation could not be completed");
        }

        return Ok(new SuccessResponseDto
        {
            Message = result.Message ?? "Comment deleted",
            Success = true
        });
    }

    [HttpGet("{taskId}/note")]
    public async Task<IActionResult> GetTaskNote(int taskId)
    {
        var result = await _taskNoteService.GetNoteAsync(taskId, User.GetUserId());
        return result.Succeeded ? Ok(result.Value) : ToTaskOperationErrorResult(result, "Could not load the task note");
    }

    [HttpPut("{taskId}/note")]
    public async Task<IActionResult> SaveTaskNote(int taskId, [FromBody] SaveTaskNoteRequest request)
    {
        var result = await _taskNoteService.SaveNoteAsync(taskId, User.GetUserId(), request);
        return result.Succeeded ? Ok(result.Value) : ToTaskOperationErrorResult(result, "Could not save the task note");
    }

    [HttpPost("{taskId}/attachments")]
    public async Task<IActionResult> AddAttachment(int taskId, [FromBody] AddAttachmentRequest? request)
    {
        var result = await _taskAttachmentService.AddAttachmentAsync(taskId, User.GetUserId(), request);
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not add the file");
    }

    [HttpDelete("{taskId}/attachments/{attachmentId}")]
    public async Task<IActionResult> DeleteAttachment(int taskId, int attachmentId)
    {
        var result = await _taskAttachmentService.DeleteAttachmentAsync(taskId, attachmentId, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not delete the file");
    }

    [HttpGet("{taskId}/subtasks")]
    public async Task<IActionResult> GetSubTasks(int taskId)
    {
        var result = await _taskSubTaskService.ListAsync(taskId, User.GetUserId());
        if (!result.Succeeded)
        {
            return ToTaskOperationErrorResult(result, "Could not load subtasks");
        }

        return Ok(result.Value!.Select(s => new SubTaskResponseDto
        {
            Id = s.Id,
            TaskId = s.TaskId,
            Title = s.Title,
            IsCompleted = s.IsCompleted,
            Assignee = s.Assignee,
            AssigneeId = s.AssigneeId,
            CreatedAt = s.CreatedAt,
            CompletedAt = s.CompletedAt
        }).ToList());
    }

    [HttpPost("{taskId}/subtasks")]
    public async Task<IActionResult> AddSubTask(int taskId, [FromBody] AddSubTaskRequest request)
    {
        var result = await _taskSubTaskService.CreateAsync(taskId, User.GetUserId(), request);
        if (!result.Succeeded)
        {
            return ToTaskOperationErrorResult(result, "Could not create the subtask");
        }

        return Ok(new CreateSubTaskResponseDto
        {
            id = result.Value!.Id,
            message = "Subtask created"
        });
    }

    [HttpPut("{taskId}/subtasks/{subtaskId}")]
    public async Task<IActionResult> UpdateSubTask(int taskId, int subtaskId, [FromBody] UpdateSubTaskRequest request)
    {
        var result = await _taskSubTaskService.UpdateAsync(taskId, subtaskId, User.GetUserId(), request);
        if (!result.Succeeded)
        {
            return ToTaskOperationErrorResult(result, "Could not update the subtask");
        }

        return Ok(new SuccessResponseDto
        {
            Message = result.Message ?? "Subtask updated",
            Success = true
        });
    }

    [HttpDelete("{taskId}/subtasks/{subtaskId}")]
    public async Task<IActionResult> DeleteSubTask(int taskId, int subtaskId)
    {
        var result = await _taskSubTaskService.DeleteAsync(taskId, subtaskId, User.GetUserId());
        if (!result.Succeeded)
        {
            return ToTaskOperationErrorResult(result, "Could not delete the subtask");
        }

        return Ok(new SuccessResponseDto
        {
            Message = result.Message ?? "Subtask deleted",
            Success = true
        });
    }

    [HttpGet("{taskId}/history")]
    public async Task<IActionResult> GetTaskHistory(int taskId)
    {
        var result = await _taskHistoryService.GetHistoryAsync(taskId, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not load task history");
    }

    [HttpGet("{taskId}/git/commits")]
    public async Task<IActionResult> GetTaskGitCommits(int taskId)
    {
        var result = await _taskDevelopmentService.GetGitCommitsAsync(taskId, User.GetUserId());
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskOperationErrorResult(result, "Could not load task commits");
    }

    [HttpPost("branch")]
    public async Task<IActionResult> CreateTaskBranch([FromBody] CreateTaskBranchRequest request)
    {
        var result = await _taskDevelopmentService.CreateBranchAsync(request, User.GetUserId());
        if (result.Succeeded && result.Value?.OperationState is string state && state != "Completed")
            return StatusCode(202, result.Value);
        return result.Succeeded
            ? Ok(result.Value)
            : ToTaskBranchErrorResult(result);
    }


    /// <summary>If-Match carries the revision (0x and 16 hex digits) in quotes, as HTTP entity tags do.</summary>
    private static string? UnquoteRevision(string? entityTag)
    {
        const int quotedRevisionLength = 20;
        return entityTag?.Length == quotedRevisionLength && entityTag[0] == '"' && entityTag[^1] == '"'
            ? entityTag[1..^1]
            : entityTag;
    }

    private IActionResult ToTaskOperationErrorResult<T>(OperationResult<T> result, string fallbackMessage)
        => ToErrorResult(result.ErrorType, result.Message, result.Code, fallbackMessage);

    private IActionResult ToTaskOperationErrorResult(OperationResult result, string fallbackMessage)
        => ToErrorResult(result.ErrorType, result.Message, result.Code, fallbackMessage);

    private IActionResult ToErrorResult(OperationErrorType errorType, string? message, string? code, string fallbackMessage)
    {
        return errorType switch
        {
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = message ?? "Invalid request" }),
            OperationErrorType.Unauthorized => StatusCode(401, new ApiErrorMessageDto { message = message ?? "Invalid token" }),
            OperationErrorType.Forbidden => Forbid(),
            OperationErrorType.NotFound => NotFound(),
            OperationErrorType.Conflict => Conflict(new TaskOperationErrorDto { message = message, reloadRequired = true, code = code }),
            OperationErrorType.PreconditionRequired => StatusCode(428, new TaskOperationErrorDto { message = message, reloadRequired = true, code = code }),
            OperationErrorType.ServiceUnavailable => StatusCode(503, new { message = "Task concurrency capability unavailable." }),
            _ => StatusCode(500, new ErrorResponseDto { Message = message ?? fallbackMessage })
        };
    }

    private bool IsGlobalConcurrencyEnabled()
    {
        var configuration = HttpContext?.RequestServices?.GetService<IConfiguration>();
        return configuration is not null && TaskConcurrency.Enabled(configuration);
    }

    private IActionResult ToTaskBranchErrorResult(OperationResult<CreateTaskBranchResponseDto> result)
    {
        return result.ErrorType switch
        {
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? "Invalid request" }),
            OperationErrorType.Unauthorized => StatusCode(401, new ApiErrorMessageDto { message = result.Message ?? "Invalid token" }),
            OperationErrorType.Forbidden => Forbid(),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? "Task not found" }),
            OperationErrorType.PreconditionRequired => StatusCode(428, new TaskOperationErrorDto { message = result.Message, code = result.Code }),
            OperationErrorType.Conflict when IsGlobalConcurrencyEnabled() => Conflict(new TaskOperationErrorDto { message = result.Message, reloadRequired = true, code = result.Code }),
            OperationErrorType.ServiceUnavailable => StatusCode(503, new { message = "Task concurrency capability unavailable." }),
            OperationErrorType.Conflict when string.Equals(result.Message, "Could not create the branch", StringComparison.Ordinal) =>
                StatusCode(500, new ApiErrorMessageDto { message = "Could not create the branch" }),
            _ => StatusCode(500, new ErrorResponseDto { Message = result.Message ?? "Could not create the task branch" })
        };
    }
}
