using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Application.UserManagement.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[Route("api/products/{productId}/tickets")]
[Authorize]
public class SupportTicketsController : ControllerBase
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";
    private const string ListErrorMessage = "Error fetching tickets";

    private readonly ISupportTicketListService _listService;
    private readonly ISupportTicketDetailService _detailService;
    private readonly ISupportTicketTaskConversionService _taskConversionService;
    private readonly ISupportTicketCreateService _createService;
    private readonly ISupportTicketUpdateService _updateService;
    private readonly ISupportTicketLifecycleService _lifecycleService;
    private readonly ISupportTicketResponseService _responseService;
    private readonly ISupportTicketHistoryService _historyService;
    private readonly ISupportTicketChatService _chatService;
    private readonly ISupportTicketUserDepartmentService _userDepartmentService;
    private readonly IWorkItemAccessService _workItemAccessService;
    private readonly bool _advertiseReplyReceipts;

    public SupportTicketsController(
        ISupportTicketListService listService,
        ISupportTicketDetailService detailService,
        ISupportTicketTaskConversionService taskConversionService,
        ISupportTicketCreateService createService,
        ISupportTicketUpdateService updateService,
        ISupportTicketLifecycleService lifecycleService,
        ISupportTicketResponseService responseService,
        ISupportTicketHistoryService historyService,
        ISupportTicketChatService chatService,
        ISupportTicketUserDepartmentService userDepartmentService,
        IWorkItemAccessService workItemAccessService,
        IConfiguration? configuration = null)
    {
        _listService = listService;
        _detailService = detailService;
        _taskConversionService = taskConversionService;
        _createService = createService;
        _updateService = updateService;
        _lifecycleService = lifecycleService;
        _responseService = responseService;
        _historyService = historyService;
        _chatService = chatService;
        _userDepartmentService = userDepartmentService;
        _workItemAccessService = workItemAccessService;
        _advertiseReplyReceipts = configuration?.GetValue<bool>("SupportOperations:ReplyReceiptsEnabled") == true;
    }

    [HttpGet("user-department")]
    public async Task<IActionResult> GetUserDepartment(int productId)
    {
        var departmentResult = await _userDepartmentService.GetUserDepartmentAsync(productId, HttpContext.RequestAborted);

        if (!departmentResult.Succeeded)
            return ErrorResult(departmentResult.ErrorType, "Error getting user department");

        return Ok(new UserDepartmentDto
        {
            departmentId = departmentResult.Value!.DepartmentId,
            department = departmentResult.Value.Department,
            role = departmentResult.Value.Role,
            found = departmentResult.Value.Found
        });
    }

    [HttpGet]
    public async Task<IActionResult> GetTickets(
        int productId,
        [FromQuery] string status = "all",
        [FromQuery] int? departmentId = null,
        [FromQuery] string priority = "all",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        var listResult = await _listService.ListAsync(productId, new SupportTicketListRequest
        {
            Status = status,
            DepartmentId = departmentId,
            Priority = priority,
            Page = page,
            PageSize = pageSize,
            Mode = SupportTicketListMode.Accessible
        }, HttpContext.RequestAborted);

        if (!listResult.Succeeded)
            return ErrorResult(listResult.ErrorType, ListErrorMessage);

        // This list has no total and never reported its page.
        return Ok(new TicketListResponseDto { tickets = listResult.Value!.Tickets.ToList() });
    }

    [HttpGet("from-department")]
    public async Task<IActionResult> GetTicketsFromMyDepartments(
        int productId,
        [FromQuery] string status = "all",
        [FromQuery] string priority = "all",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        var listResult = await ListForDepartmentsAsync(productId, status, priority, page, pageSize, SupportTicketListMode.FromDepartments);
        return listResult.Succeeded
            ? Ok(ToPagedResponse(listResult.Value!))
            : ErrorResult(listResult.ErrorType, ListErrorMessage, detail: ListErrorMessage);
    }

    [HttpGet("to-department")]
    public async Task<IActionResult> GetTicketsToMyDepartments(
        int productId,
        [FromQuery] string status = "all",
        [FromQuery] string priority = "all",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        var listResult = await ListForDepartmentsAsync(productId, status, priority, page, pageSize, SupportTicketListMode.ToDepartments);
        return listResult.Succeeded
            ? Ok(ToPagedResponse(listResult.Value!))
            : ErrorResult(listResult.ErrorType, ListErrorMessage);
    }

    [HttpGet("all")]
    public async Task<IActionResult> GetTicketsAll(
        int productId,
        [FromQuery] string scope = "all-tickets",
        [FromQuery] List<string>? status = null,
        [FromQuery] string priority = "all",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string search = "",
        [FromQuery] string sort = "recently-updated")
    {
        var listResult = await _listService.ListAsync(productId, new SupportTicketListRequest
        {
            Search = search,
            Sort = sort,
            Statuses = status ?? new List<string>(),
            Priority = priority,
            Scope = scope,
            Page = page,
            PageSize = pageSize,
            Mode = SupportTicketListMode.Scoped
        }, HttpContext.RequestAborted);

        if (!listResult.Succeeded)
            return ErrorResult(listResult.ErrorType, ListErrorMessage);

        return Ok(new
        {
            summary = listResult.Value!.Summary,
            tickets = listResult.Value.Tickets.ToList(),
            totalCount = listResult.Value.TotalCount,
            page = listResult.Value.Page,
            pageSize = listResult.Value.PageSize
        });
    }

    [HttpGet("{ticketId}")]
    public async Task<IActionResult> GetTicketDetail(int productId, int ticketId)
    {
        var accessResult = await GuardTicketAccessAsync(productId, ticketId);
        if (accessResult != null)
            return accessResult;

        var detailResult = await _detailService.GetDetailAsync(productId, ticketId, HttpContext.RequestAborted);
        if (!detailResult.Succeeded)
        {
            return detailResult.ErrorType switch
            {
                OperationErrorType.NotFound => NotFound(),
                _ => ErrorResult(detailResult.ErrorType, "Error fetching ticket details")
            };
        }

        var detail = detailResult.Value!;
        // Advertise reply idempotency only when it is enabled AND the receipt schema is installed.
        if (_advertiseReplyReceipts && await _responseService.ReplyReceiptsAvailableAsync(HttpContext.RequestAborted))
            Response.Headers["Support-Reply-Idempotency"] = "v1";

        return Ok(new
        {
            ticket = detail.Ticket,
            responses = detail.Responses,
            attachments = detail.Attachments,
            linkedTasks = detail.LinkedTasks
        });
    }

    [HttpPost("{ticketId}/convert-to-task")]
    public async Task<IActionResult> ConvertTicketToTask(int productId, int ticketId, [FromBody] ConvertTicketToTaskDto dto)
    {
        var accessResult = await GuardTicketAccessAsync(productId, ticketId);
        if (accessResult != null)
            return accessResult;

        var conversionResult = await _taskConversionService.ConvertAsync(productId, ticketId, dto);

        if (!conversionResult.Succeeded)
        {
            return conversionResult.ErrorType switch
            {
                OperationErrorType.NotFound => NotFound(new ErrorResponseDto { Message = conversionResult.Message ?? "Ticket not found" }),
                OperationErrorType.Validation => BadRequest(new ErrorResponseDto { Message = conversionResult.Message ?? "Invalid request" }),
                _ => ErrorResult(conversionResult.ErrorType, "Error converting ticket to task")
            };
        }

        var conversion = conversionResult.Value!;
        return Ok(new
        {
            message = "Ticket converted to task successfully",
            task = new { id = conversion.TaskId, title = conversion.Title },
            linkedTasks = conversion.LinkedTasks
        });
    }

    [HttpPost]
    public async Task<IActionResult> CreateTicket(int productId, [FromBody] CreateTicketDto dto)
    {
        var createResult = await _createService.CreateAsync(productId, new CreateSupportTicketRequest
        {
            Title = dto.Title,
            Description = dto.Description,
            Priority = dto.Priority,
            ToDepartment = dto.ToDepartment,
            IdempotencyKey = Request.Headers.TryGetValue(IdempotencyKeyHeader, out var idempotencyKey) ? idempotencyKey.ToString() : null
        });

        if (!createResult.Succeeded)
        {
            return createResult.ErrorType switch
            {
                OperationErrorType.Validation => BadRequest(new ErrorBodyDto { error = createResult.Message ?? "Invalid ticket" }),
                OperationErrorType.Conflict => Conflict(new ErrorBodyDto { error = createResult.Message ?? "Ticket creation conflict", code = createResult.Code }),
                OperationErrorType.ServiceUnavailable => StatusCode(503, new ErrorBodyDto { error = createResult.Message ?? "Receipt schema unavailable" }),
                _ => ErrorResult(createResult.ErrorType, "Error creating ticket")
            };
        }

        return StatusCode(201, new CreateTicketResponseDto
        {
            Id = createResult.Value!.TicketId,
            Message = "Ticket created"
        });
    }

    [HttpPut("{ticketId}")]
    public async Task<IActionResult> UpdateTicket(int productId, int ticketId, [FromBody] UpdateTicketDto dto)
    {
        var updateResult = await _updateService.UpdateAsync(productId, ticketId, new UpdateSupportTicketRequest
        {
            Status = dto.Status,
            AssignedTo = dto.AssignedTo,
            AssignedToSpecified = dto.AssignedToSpecified,
            Priority = dto.Priority
        });

        if (!updateResult.Succeeded)
        {
            return updateResult.ErrorType switch
            {
                OperationErrorType.Validation => BadRequest(new ErrorBodyDto { error = updateResult.Message ?? "Invalid ticket update", code = updateResult.Code }),
                OperationErrorType.NotFound => NotFound(),
                OperationErrorType.Conflict => Conflict(new ErrorBodyDto { error = updateResult.Message ?? "Ticket update conflict", code = updateResult.Code }),
                _ => ErrorResult(updateResult.ErrorType, "Error updating ticket")
            };
        }

        return Ok(new ApiSuccessDto { success = true });
    }

    [HttpDelete("{ticketId}")]
    public async Task<IActionResult> DeleteTicket(int productId, int ticketId)
    {
        var accessResult = await GuardTicketAccessAsync(productId, ticketId);
        if (accessResult != null)
            return accessResult;

        var deleteResult = await _lifecycleService.DeleteAsync(productId, ticketId);

        if (!deleteResult.Succeeded)
        {
            return deleteResult.ErrorType switch
            {
                OperationErrorType.NotFound => NotFound(),
                _ => ErrorResult(deleteResult.ErrorType, "Error deleting ticket")
            };
        }

        return Ok(new ApiSuccessDto { success = true });
    }

    [HttpPost("{ticketId}/responses")]
    public async Task<IActionResult> AddResponse(int productId, int ticketId, [FromBody] AddResponseDto dto)
    {
        var accessResult = await GuardTicketAccessAsync(productId, ticketId);
        if (accessResult != null)
            return accessResult;

        var responseResult = await _responseService.AddAsync(productId, ticketId, new AddTicketResponseRequest
        {
            Content = dto.Content,
            IdempotencyKey = ReadReplyIdempotencyKey()
        }, HttpContext.RequestAborted);

        if (!responseResult.Succeeded)
        {
            return responseResult.ErrorType switch
            {
                OperationErrorType.Validation => BadRequest(new ErrorBodyDto { error = responseResult.Message ?? "Response content is required" }),
                OperationErrorType.Conflict => Conflict(new ErrorBodyDto { error = "Idempotency-Key has already been used", code = responseResult.Code }),
                OperationErrorType.ServiceUnavailable => StatusCode(503, new ErrorBodyDto { error = "Support reply is temporarily unavailable", code = "support_reply_receipt_unavailable" }),
                OperationErrorType.NotFound => NotFound(),
                _ => ErrorResult(responseResult.ErrorType, "Error adding response")
            };
        }

        return Ok(new CreateTicketResponseResponseDto
        {
            Id = responseResult.Value!.ResponseId
        });
    }

    [HttpDelete("{ticketId}/responses/{responseId}")]
    public async Task<IActionResult> DeleteResponse(int productId, int ticketId, int responseId)
    {
        var accessResult = await GuardTicketAccessAsync(productId, ticketId);
        if (accessResult != null)
            return accessResult;

        var deleteResult = await _responseService.DeleteAsync(productId, ticketId, responseId);

        if (!deleteResult.Succeeded)
        {
            return deleteResult.ErrorType switch
            {
                OperationErrorType.NotFound => NotFound(),
                _ => ErrorResult(deleteResult.ErrorType, "Error deleting response")
            };
        }

        return Ok(new ApiSuccessDto { success = true });
    }

    [HttpGet("~/api/chat/support-tickets/{productId}")]
    public async Task<IActionResult> GetSupportTickets(int productId, [FromQuery] string? search = null)
    {
        var ticketsResult = await _chatService.SearchAccessibleTicketsAsync(productId, search, HttpContext.RequestAborted);

        if (!ticketsResult.Succeeded)
            return ErrorResult(ticketsResult.ErrorType, "Error fetching support tickets");

        return Ok(ticketsResult.Value);
    }

    [HttpPost("~/api/chat/send-support-ticket-message")]
    public async Task<IActionResult> SendSupportTicketMessage([FromBody] SendSupportTicketMessageRequest request)
    {
        var accessResult = await GuardTicketChatLinkAccessAsync(request.ProductId, request.TicketId, request.GroupId);
        if (accessResult != null)
            return accessResult;

        var sendResult = await _chatService.SendTicketMessageAsync(request);

        if (!sendResult.Succeeded)
        {
            return sendResult.ErrorType switch
            {
                OperationErrorType.NotFound => NotFound("Support ticket not found"),
                _ => ErrorResult(sendResult.ErrorType, "Error sending support ticket message")
            };
        }

        return Ok(new TicketDataResponseDto<TicketDetailDto>
        {
            TicketData = ToTicketDetailDto(sendResult.Value!)
        });
    }

    [HttpGet("{ticketId}/history")]
    public async Task<IActionResult> GetTicketHistory(int productId, int ticketId)
    {
        var accessResult = await GuardTicketAccessAsync(productId, ticketId);
        if (accessResult != null)
            return accessResult;

        var historyResult = await _historyService.GetHistoryAsync(productId, ticketId, HttpContext.RequestAborted);

        if (!historyResult.Succeeded)
            return ErrorResult(historyResult.ErrorType, "Error fetching ticket history");

        return Ok(new HistoryResponseDto<TicketHistoryItemDto>
        {
            history = historyResult.Value!.ToList()
        });
    }

    private async Task<IActionResult?> GuardTicketAccessAsync(int productId, int ticketId)
    {
        var userId = User.GetUserId();
        if (userId == 0)
            return Unauthorized();

        var ticketProductId = await _workItemAccessService.GetSupportTicketProductIdAsync(ticketId);
        if (!ticketProductId.HasValue || ticketProductId.Value != productId)
            return NotFound();

        if (!await _workItemAccessService.CanAccessSupportTicketAsync(ticketId, userId))
            return Forbid();

        return null;
    }

    private async Task<IActionResult?> GuardTicketChatLinkAccessAsync(int productId, int ticketId, int groupId)
    {
        var ticketGuard = await GuardTicketAccessAsync(productId, ticketId);
        if (ticketGuard != null)
            return ticketGuard;

        var userId = User.GetUserId();
        if (!await _workItemAccessService.CanLinkSupportTicketToChatGroupAsync(ticketId, groupId, userId))
            return Forbid();

        return null;
    }

    private Task<OperationResult<SupportTicketListResult>> ListForDepartmentsAsync(
        int productId, string status, string priority, int page, int pageSize, SupportTicketListMode mode)
        => _listService.ListAsync(productId, new SupportTicketListRequest
        {
            Status = status,
            Priority = priority,
            Page = page,
            PageSize = pageSize,
            Mode = mode
        }, HttpContext.RequestAborted);

    /// <summary>Null when the header is absent; empty, which validation rejects, when it was sent more than once.</summary>
    private string? ReadReplyIdempotencyKey()
    {
        if (!Request.Headers.TryGetValue(IdempotencyKeyHeader, out var values))
            return null;
        return values.Count == 1 ? values[0] ?? "" : "";
    }

    /// <summary>The answers every ticket endpoint shares; anything not mapped by the endpoint itself is a server error.</summary>
    private IActionResult ErrorResult(OperationErrorType errorType, string serverErrorMessage, string detail = "") => errorType switch
    {
        OperationErrorType.Unauthorized => Unauthorized(),
        OperationErrorType.Forbidden => Forbid(),
        _ => StatusCode(500, new ErrorResponseDto { Message = serverErrorMessage, Error = detail })
    };

    private static TicketListResponseDto ToPagedResponse(SupportTicketListResult result) => new()
    {
        tickets = result.Tickets.ToList(),
        totalCount = result.TotalCount,
        page = result.Page,
        pageSize = result.PageSize
    };

    private static TicketDetailDto ToTicketDetailDto(SupportTicketChatItem ticket)
    {
        return new TicketDetailDto
        {
            id = ticket.Id,
            title = ticket.Title,
            description = ticket.Description,
            status = ticket.Status,
            priority = ticket.Priority,
            fromDepartmentId = ticket.FromDepartmentId,
            toDepartmentId = ticket.ToDepartmentId,
            fromDepartment = ticket.FromDepartment,
            toDepartment = ticket.ToDepartment,
            createdBy = ticket.CreatedBy,
            assignedTo = ticket.AssignedTo,
            createdAt = ticket.CreatedAt,
            updatedAt = ticket.UpdatedAt
        };
    }
}
