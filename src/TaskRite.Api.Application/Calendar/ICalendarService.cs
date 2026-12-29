using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Calendar;

public interface ICalendarService
{
    Task<OperationResult<IReadOnlyCollection<CalendarEventDto>>> GetEventsAsync(CalendarFilterDto filter, CancellationToken cancellationToken = default);
    Task<OperationResult<CalendarEventDetailDto>> GetEventAsync(int eventId, int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<CalendarWriteResultDto>> CreateEventAsync(CreateCalendarEventDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<CalendarWriteResultDto>> UpdateEventAsync(int eventId, UpdateCalendarEventDto request, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteEventAsync(int eventId, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<CalendarInvitationDto>>> GetInvitationsAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateInvitationStatusAsync(int eventId, UpdateInvitationStatusDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<CalendarAgendaItemDto>>> GetAgendaAsync(CalendarFilterDto filter, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<CalendarTaskItemDto>>> GetTasksAsync(CalendarFilterDto filter, CancellationToken cancellationToken = default);
    Task<OperationResult<CalendarWriteResultDto>> AddNoteAsync(int eventId, SaveCalendarEventNoteDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<CalendarWriteResultDto>> UpdateNoteAsync(int eventId, int noteId, SaveCalendarEventNoteDto request, CancellationToken cancellationToken = default);
}

