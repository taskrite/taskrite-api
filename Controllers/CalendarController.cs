using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/calendar")]
public sealed class CalendarController : ControllerBase
{
    private readonly ICalendarService _calendarService;

    public CalendarController(ICalendarService calendarService)
    {
        _calendarService = calendarService;
    }

    [HttpGet("events")]
    public async Task<IActionResult> GetEvents([FromQuery] CalendarFilterDto filter, CancellationToken cancellationToken)
    {
        var result = await _calendarService.GetEventsAsync(filter, cancellationToken);
        return ToResult(result, "Could not load events");
    }

    [HttpGet("events/{id:int}")]
    public async Task<IActionResult> GetEvent(int id, [FromQuery] int productId, CancellationToken cancellationToken)
    {
        var result = await _calendarService.GetEventAsync(id, productId, cancellationToken);
        return ToResult(result, "Could not load event details");
    }

    [HttpPost("events")]
    public async Task<IActionResult> CreateEvent([FromBody] CreateCalendarEventDto request, CancellationToken cancellationToken)
    {
        var result = await _calendarService.CreateEventAsync(request, cancellationToken);
        return ToResult(result, "Could not create the event");
    }

    [HttpPut("events/{id:int}")]
    public async Task<IActionResult> UpdateEvent(int id, [FromBody] UpdateCalendarEventDto request, CancellationToken cancellationToken)
    {
        var result = await _calendarService.UpdateEventAsync(id, request, cancellationToken);
        return ToResult(result, "Could not update the event");
    }

    [HttpDelete("events/{id:int}")]
    public async Task<IActionResult> DeleteEvent(int id, CancellationToken cancellationToken)
    {
        var result = await _calendarService.DeleteEventAsync(id, cancellationToken);
        return ToResult(result, "Could not delete the event");
    }

    [HttpGet("invitations")]
    public async Task<IActionResult> GetInvitations([FromQuery] int productId, CancellationToken cancellationToken)
    {
        var result = await _calendarService.GetInvitationsAsync(productId, cancellationToken);
        return ToResult(result, "Could not load invitations");
    }

    [HttpPut("invitations/{eventId:int}/status")]
    public async Task<IActionResult> UpdateInvitationStatus(int eventId, [FromBody] UpdateInvitationStatusDto request, CancellationToken cancellationToken)
    {
        var result = await _calendarService.UpdateInvitationStatusAsync(eventId, request, cancellationToken);
        return ToResult(result, "Could not update the invitation status");
    }

    [HttpGet("agenda")]
    public async Task<IActionResult> GetAgenda([FromQuery] CalendarFilterDto filter, CancellationToken cancellationToken)
    {
        var result = await _calendarService.GetAgendaAsync(filter, cancellationToken);
        return ToResult(result, "Could not load agenda data");
    }

    [HttpGet("tasks")]
    public async Task<IActionResult> GetTasks([FromQuery] CalendarFilterDto filter, CancellationToken cancellationToken)
    {
        var result = await _calendarService.GetTasksAsync(filter, cancellationToken);
        return ToResult(result, "Could not load task data");
    }

    [HttpPost("events/{eventId:int}/notes")]
    public async Task<IActionResult> AddNote(int eventId, [FromBody] SaveCalendarEventNoteDto request, CancellationToken cancellationToken)
    {
        var result = await _calendarService.AddNoteAsync(eventId, request, cancellationToken);
        return ToResult(result, "Could not save the event note");
    }

    [HttpPut("events/{eventId:int}/notes/{noteId:int}")]
    public async Task<IActionResult> UpdateNote(int eventId, int noteId, [FromBody] SaveCalendarEventNoteDto request, CancellationToken cancellationToken)
    {
        var result = await _calendarService.UpdateNoteAsync(eventId, noteId, request, cancellationToken);
        return ToResult(result, "Could not update the event note");
    }

    private IActionResult ToResult(OperationResult result, string fallbackMessage)
    {
        return result.ErrorType switch
        {
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.Unauthorized => StatusCode(401, new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            _ => Ok(new SuccessResponseDto { Message = result.Message ?? "Operation completed", Success = true })
        };
    }

    private IActionResult ToResult<T>(OperationResult<T> result, string fallbackMessage)
    {
        return result.ErrorType switch
        {
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.NotFound => NotFound(new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            OperationErrorType.Unauthorized => StatusCode(401, new ApiErrorMessageDto { message = result.Message ?? fallbackMessage }),
            _ => Ok(result.Value)
        };
    }
}

