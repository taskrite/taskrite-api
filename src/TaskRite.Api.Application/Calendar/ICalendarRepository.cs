using TaskRite.Api.Application.Calendar.Models;

namespace TaskRite.Api.Application.Calendar;

/// <summary>What decides when an event's reminder is sent.</summary>
public sealed record CalendarEventSchedule(DateTime StartDateTime, int? ReminderMinutes);

public interface ICalendarRepository
{
    Task<bool> ProductExistsAsync(int productId, CancellationToken cancellationToken = default);
    Task<bool> EventExistsAsync(int eventId, CancellationToken cancellationToken = default);
    Task<int?> GetEventProductIdAsync(int eventId, CancellationToken cancellationToken = default);
    Task<CalendarEventSchedule?> GetEventScheduleAsync(int eventId, CancellationToken cancellationToken = default);
    Task<bool> CanUserViewEventAsync(int eventId, int userId, CancellationToken cancellationToken = default);
    Task<bool> CanUserEditEventAsync(int eventId, int userId, CancellationToken cancellationToken = default);
    Task<bool> CanUserRespondInvitationAsync(int eventId, int userId, CancellationToken cancellationToken = default);
    Task<bool> RelatedTaskExistsAsync(int productId, int taskId, CancellationToken cancellationToken = default);
    Task<bool> DepartmentExistsAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<CalendarEventDto>> GetEventsAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default);
    Task<CalendarEventDetailDto?> GetEventDetailAsync(int eventId, int userId, CancellationToken cancellationToken = default);
    Task<int> CreateEventAsync(CreateCalendarEventDto request, int userId, CancellationToken cancellationToken = default);
    Task UpdateEventAsync(int eventId, UpdateCalendarEventDto request, int userId, CancellationToken cancellationToken = default);
    Task DeleteEventAsync(int eventId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<CalendarInvitationDto>> GetInvitationsAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task UpdateInvitationStatusAsync(int eventId, int userId, UpdateInvitationStatusDto request, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<CalendarAgendaItemDto>> GetAgendaAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<CalendarTaskItemDto>> GetTasksAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default);
    Task<int> AddNoteAsync(int eventId, int userId, string note, CancellationToken cancellationToken = default);
    Task UpdateNoteAsync(int eventId, int noteId, int userId, string note, CancellationToken cancellationToken = default);
}

