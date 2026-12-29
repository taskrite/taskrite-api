using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.Calendar;

public sealed class CalendarService : ICalendarService
{
    private static readonly HashSet<string> AllowedInvitationStatuses = new(StringComparer.OrdinalIgnoreCase) { "Pending", "Accepted", "Declined", "Tentative" };
    private static readonly HashSet<string> AllowedVisibility = new(StringComparer.OrdinalIgnoreCase) { "Private", "Team", "Department", "Company" };

    // The repository checks access again inside its transaction; this is the answer when that check fails.
    private const string AccessChangedMessage = "Calendar access changed or resource scope is invalid.";

    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ICalendarRepository _repository;
    private readonly InstallationTimeZone _timeZone;
    private readonly ICalendarRealtimeNotifier? _realtimeNotifier;

    public CalendarService(ICurrentUserService currentUser, IProductAccessService productAccess, ICalendarRepository repository, InstallationTimeZone timeZone, ICalendarRealtimeNotifier? realtimeNotifier = null)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _timeZone = timeZone;
        _realtimeNotifier = realtimeNotifier;
    }

    public async Task<OperationResult<IReadOnlyCollection<CalendarEventDto>>> GetEventsAsync(CalendarFilterDto filter, CancellationToken cancellationToken = default)
    {
        var access = await ValidateFilterAccessAsync(filter, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<CalendarEventDto>>();
        return OperationResult<IReadOnlyCollection<CalendarEventDto>>.Success(
            await _repository.GetEventsAsync(NormalizeFilter(filter), _currentUser.UserId, cancellationToken));
    }

    public async Task<OperationResult<CalendarEventDetailDto>> GetEventAsync(int eventId, int productId, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<CalendarEventDetailDto>();
        if (productId <= 0)
            return OperationResult<CalendarEventDetailDto>.Validation("ProductId is required");

        var eventProductId = await _repository.GetEventProductIdAsync(eventId, cancellationToken);
        if (!eventProductId.HasValue || eventProductId.Value != productId)
            return OperationResult<CalendarEventDetailDto>.NotFound("Event not found");

        if (!await _productAccess.HasAccessAsync(eventProductId.Value, _currentUser.UserId, cancellationToken))
            return OperationResult<CalendarEventDetailDto>.Forbidden("You do not have access to this product");

        if (!await _repository.CanUserViewEventAsync(eventId, _currentUser.UserId, cancellationToken))
            return OperationResult<CalendarEventDetailDto>.Forbidden("You do not have permission to view this event");

        var detail = await _repository.GetEventDetailAsync(eventId, _currentUser.UserId, cancellationToken);
        return detail == null
            ? OperationResult<CalendarEventDetailDto>.NotFound("Event not found")
            : OperationResult<CalendarEventDetailDto>.Success(detail);
    }

    public async Task<OperationResult<CalendarWriteResultDto>> CreateEventAsync(CreateCalendarEventDto request, CancellationToken cancellationToken = default)
    {
        try
        {
            var validation = await ValidateCreateRequestAsync(request, cancellationToken);
            if (!validation.Succeeded)
                return validation.ToFailure<CalendarWriteResultDto>();

            var eventId = await _repository.CreateEventAsync(request, _currentUser.UserId, cancellationToken);
            await NotifyCalendarChangedAsync(request.ProductId, eventId, "created", cancellationToken);
            return OperationResult<CalendarWriteResultDto>.Success(new CalendarWriteResultDto { Id = eventId, Message = "Event created" });
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<CalendarWriteResultDto>.Forbidden(AccessChangedMessage);
        }
    }

    public async Task<OperationResult<CalendarWriteResultDto>> UpdateEventAsync(int eventId, UpdateCalendarEventDto request, CancellationToken cancellationToken = default)
    {
        try
        {
            var validation = await ValidateUpdateRequestAsync(eventId, request, cancellationToken);
            if (!validation.Succeeded)
                return validation.ToFailure<CalendarWriteResultDto>();

            var productId = await _repository.GetEventProductIdAsync(eventId, cancellationToken);
            await _repository.UpdateEventAsync(eventId, request, _currentUser.UserId, cancellationToken);
            if (productId.HasValue)
                await NotifyCalendarChangedAsync(productId.Value, eventId, "updated", cancellationToken);
            return OperationResult<CalendarWriteResultDto>.Success(new CalendarWriteResultDto { Id = eventId, Message = "Event updated" });
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<CalendarWriteResultDto>.Forbidden(AccessChangedMessage);
        }
    }

    public async Task<OperationResult> DeleteEventAsync(int eventId, CancellationToken cancellationToken = default)
    {
        try
        {
            var auth = ValidateAuthenticated();
            if (!auth.Succeeded)
                return auth;
            if (!await _repository.EventExistsAsync(eventId, cancellationToken))
                return OperationResult.NotFound("Event not found");
            var actualProductId = await _repository.GetEventProductIdAsync(eventId, cancellationToken);
            if (!actualProductId.HasValue || !await _productAccess.HasAccessAsync(actualProductId.Value, _currentUser.UserId, cancellationToken))
                return OperationResult.Forbidden("Calendar Product access denied.");
            if (!await _repository.CanUserEditEventAsync(eventId, _currentUser.UserId, cancellationToken))
                return OperationResult.Forbidden("You do not have permission to delete this event");

            var productId = await _repository.GetEventProductIdAsync(eventId, cancellationToken);
            await _repository.DeleteEventAsync(eventId, _currentUser.UserId, cancellationToken);
            if (productId.HasValue)
                await NotifyCalendarChangedAsync(productId.Value, eventId, "deleted", cancellationToken);
            return OperationResult.Success("Event deleted");
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult.Forbidden(AccessChangedMessage);
        }
    }

    public async Task<OperationResult<IReadOnlyCollection<CalendarInvitationDto>>> GetInvitationsAsync(int productId, CancellationToken cancellationToken = default)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth.ToFailure<IReadOnlyCollection<CalendarInvitationDto>>();
        if (productId <= 0)
            return OperationResult<IReadOnlyCollection<CalendarInvitationDto>>.Validation("ProductId is required");
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<IReadOnlyCollection<CalendarInvitationDto>>.Forbidden("You do not have access to this product");

        return OperationResult<IReadOnlyCollection<CalendarInvitationDto>>.Success(
            await _repository.GetInvitationsAsync(productId, _currentUser.UserId, cancellationToken));
    }

    public async Task<OperationResult> UpdateInvitationStatusAsync(int eventId, UpdateInvitationStatusDto request, CancellationToken cancellationToken = default)
    {
        try
        {
            var auth = ValidateAuthenticated();
            if (!auth.Succeeded)
                return auth;
            if (request == null || string.IsNullOrWhiteSpace(request.Status))
                return OperationResult.Validation("Invitation status is required");
            if (!AllowedInvitationStatuses.Contains(request.Status))
                return OperationResult.Validation("Invalid invitation status");
            if (!await _repository.EventExistsAsync(eventId, cancellationToken))
                return OperationResult.NotFound("Event not found");
            if (!await _repository.CanUserRespondInvitationAsync(eventId, _currentUser.UserId, cancellationToken))
                return OperationResult.Forbidden("You can only update your own invitation status");

            var productId = await _repository.GetEventProductIdAsync(eventId, cancellationToken);
            await _repository.UpdateInvitationStatusAsync(eventId, _currentUser.UserId, request, cancellationToken);
            if (productId.HasValue)
                await NotifyCalendarChangedAsync(productId.Value, eventId, "invitation-updated", cancellationToken);
            return OperationResult.Success("Invitation status updated");
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult.Forbidden(AccessChangedMessage);
        }
    }

    public async Task<OperationResult<IReadOnlyCollection<CalendarAgendaItemDto>>> GetAgendaAsync(CalendarFilterDto filter, CancellationToken cancellationToken = default)
    {
        var access = await ValidateFilterAccessAsync(filter, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<CalendarAgendaItemDto>>();

        return OperationResult<IReadOnlyCollection<CalendarAgendaItemDto>>.Success(
            await _repository.GetAgendaAsync(NormalizeFilter(filter), _currentUser.UserId, cancellationToken));
    }

    public async Task<OperationResult<IReadOnlyCollection<CalendarTaskItemDto>>> GetTasksAsync(CalendarFilterDto filter, CancellationToken cancellationToken = default)
    {
        var access = await ValidateFilterAccessAsync(filter, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<CalendarTaskItemDto>>();

        return OperationResult<IReadOnlyCollection<CalendarTaskItemDto>>.Success(
            await _repository.GetTasksAsync(NormalizeFilter(filter), _currentUser.UserId, cancellationToken));
    }

    public Task<OperationResult<CalendarWriteResultDto>> AddNoteAsync(int eventId, SaveCalendarEventNoteDto request, CancellationToken cancellationToken = default)
        => SaveNoteAsync(eventId, request, "You do not have permission to add a note to this event", "Meeting note saved",
            note => _repository.AddNoteAsync(eventId, _currentUser.UserId, note, cancellationToken), cancellationToken);

    public Task<OperationResult<CalendarWriteResultDto>> UpdateNoteAsync(int eventId, int noteId, SaveCalendarEventNoteDto request, CancellationToken cancellationToken = default)
        => SaveNoteAsync(eventId, request, "You do not have permission to update this event note", "Meeting note updated",
            async note =>
            {
                await _repository.UpdateNoteAsync(eventId, noteId, _currentUser.UserId, note, cancellationToken);
                return noteId;
            }, cancellationToken);

    /// <summary>Checks that the user may see the event, then runs <paramref name="save"/>, which returns the note's id.</summary>
    private async Task<OperationResult<CalendarWriteResultDto>> SaveNoteAsync(int eventId, SaveCalendarEventNoteDto request, string forbiddenMessage, string savedMessage, Func<string, Task<int>> save, CancellationToken cancellationToken)
    {
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Note))
                return OperationResult<CalendarWriteResultDto>.Validation("Note is required");
            if (!await _repository.EventExistsAsync(eventId, cancellationToken))
                return OperationResult<CalendarWriteResultDto>.NotFound("Event not found");
            if (!await _repository.CanUserViewEventAsync(eventId, _currentUser.UserId, cancellationToken))
                return OperationResult<CalendarWriteResultDto>.Forbidden(forbiddenMessage);

            var productId = await _repository.GetEventProductIdAsync(eventId, cancellationToken);
            var noteId = await save(request.Note.Trim());
            if (productId.HasValue)
                await NotifyCalendarChangedAsync(productId.Value, eventId, "note-updated", cancellationToken);
            return OperationResult<CalendarWriteResultDto>.Success(new CalendarWriteResultDto { Id = noteId, Message = savedMessage });
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<CalendarWriteResultDto>.Forbidden(AccessChangedMessage);
        }
    }

    private async Task<OperationResult> ValidateCreateRequestAsync(CreateCalendarEventDto request, CancellationToken cancellationToken)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth;
        if (request == null)
            return OperationResult.Validation("Event data is required");
        (request.StartDateTime, request.EndDateTime) = (ToStored(request.StartDateTime, request.AllDay), ToStored(request.EndDateTime, request.AllDay));
        var payloadValidation = ValidateEventPayload(request.ProductId, request.Title, request.StartDateTime, request.EndDateTime, request.Visibility, request.EventType, request.DepartmentId, request.ReminderMinutes);
        if (!payloadValidation.Succeeded)
            return payloadValidation;
        var reminderValidation = ValidateReminderTime(new(request.StartDateTime, request.ReminderMinutes), request.AllDay);
        if (!reminderValidation.Succeeded)
            return reminderValidation;
        if (!await _productAccess.HasAccessAsync(request.ProductId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden("You do not have access to this product");
        if (!await _repository.ProductExistsAsync(request.ProductId, cancellationToken))
            return OperationResult.Validation("Product not found");
        return await ValidateRelationsAsync(request.ProductId, request.RelatedTaskId, request.Visibility, request.DepartmentId, cancellationToken);
    }

    private async Task<OperationResult> ValidateUpdateRequestAsync(int eventId, UpdateCalendarEventDto request, CancellationToken cancellationToken)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth;
        if (request == null)
            return OperationResult.Validation("Event data is required");
        if (!await _repository.EventExistsAsync(eventId, cancellationToken))
            return OperationResult.NotFound("Event not found");
        if (!await _repository.CanUserEditEventAsync(eventId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden("Only the event owner can edit it");

        var productId = await _repository.GetEventProductIdAsync(eventId, cancellationToken);
        if (!productId.HasValue)
            return OperationResult.NotFound("Event not found");

        (request.StartDateTime, request.EndDateTime) = (ToStored(request.StartDateTime, request.AllDay), ToStored(request.EndDateTime, request.AllDay));
        var payloadValidation = ValidateEventPayload(productId.Value, request.Title, request.StartDateTime, request.EndDateTime, request.Visibility, request.EventType, request.DepartmentId, request.ReminderMinutes);
        if (!payloadValidation.Succeeded)
            return payloadValidation;

        // An event whose reminder time has passed stays editable as long as the schedule itself is not changed.
        var schedule = new CalendarEventSchedule(request.StartDateTime, request.ReminderMinutes);
        if (schedule != await _repository.GetEventScheduleAsync(eventId, cancellationToken))
        {
            var reminderValidation = ValidateReminderTime(schedule, request.AllDay);
            if (!reminderValidation.Succeeded)
                return reminderValidation;
        }

        return await ValidateRelationsAsync(productId.Value, request.RelatedTaskId, request.Visibility, request.DepartmentId, cancellationToken);
    }

    private async Task<OperationResult> ValidateRelationsAsync(int productId, int? relatedTaskId, string? visibility, int? departmentId, CancellationToken cancellationToken)
    {
        if (relatedTaskId.HasValue && !await _repository.RelatedTaskExistsAsync(productId, relatedTaskId.Value, cancellationToken))
            return OperationResult.Validation("Related task not found");
        if (IsDepartmentVisibility(visibility)
            && departmentId.HasValue
            && !await _repository.DepartmentExistsAsync(productId, departmentId.Value, cancellationToken))
            return OperationResult.Validation("Department not found");
        return OperationResult.Success();
    }

    private static bool IsDepartmentVisibility(string? visibility) => string.Equals(visibility, "Department", StringComparison.OrdinalIgnoreCase);

    private async Task<OperationResult> ValidateFilterAccessAsync(CalendarFilterDto filter, CancellationToken cancellationToken)
    {
        var auth = ValidateAuthenticated();
        if (!auth.Succeeded)
            return auth;
        if (filter == null || filter.ProductId <= 0)
            return OperationResult.Validation("ProductId is required");
        if (!string.IsNullOrWhiteSpace(filter.TimeZone) && InstallationTimeZone.Find(filter.TimeZone) is null)
            return OperationResult.Validation("Unknown time zone");
        if (!await _productAccess.HasAccessAsync(filter.ProductId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden("You do not have access to this product");

        return OperationResult.Success();
    }

    private static OperationResult ValidateEventPayload(int productId, string? title, DateTime startDateTime, DateTime endDateTime, string? visibility, string? eventType, int? departmentId, int? reminderMinutes)
    {
        if (productId <= 0)
            return OperationResult.Validation("ProductId is required");
        if (string.IsNullOrWhiteSpace(title))
            return OperationResult.Validation("Title is required");
        if (startDateTime == default || endDateTime == default)
            return OperationResult.Validation("Start and end dates are required");
        if (endDateTime < startDateTime)
            return OperationResult.Validation("End date cannot be earlier than the start date", "calendar_date_range_invalid");
        if (string.IsNullOrWhiteSpace(visibility) || !AllowedVisibility.Contains(visibility))
            return OperationResult.Validation("Invalid visibility");
        if (string.IsNullOrWhiteSpace(eventType))
            return OperationResult.Validation("Event type is required");
        if (IsDepartmentVisibility(visibility) && !departmentId.HasValue)
            return OperationResult.Validation("DepartmentId is required for department visibility");
        if (reminderMinutes < 0)
            return OperationResult.Validation("Reminder time cannot be negative");

        return OperationResult.Success();
    }

    /// <summary>An event with a time is stored as a moment; an all-day event keeps its calendar days.</summary>
    private DateTime ToStored(DateTime value, bool allDay)
        => value == default ? value : allDay ? _timeZone.ToWallTime(value) : _timeZone.ToStored(value);

    private OperationResult ValidateReminderTime(CalendarEventSchedule schedule, bool allDay)
        => schedule.ReminderMinutes > 0 && schedule.StartDateTime.AddMinutes(-schedule.ReminderMinutes.Value) <= (allDay ? _timeZone.Now : TurkeyTime.Now)
            ? OperationResult.Validation("Reminder time cannot be in the past", "calendar_reminder_in_past")
            : OperationResult.Success();

    private OperationResult ValidateAuthenticated()
        => _currentUser.IsAuthenticated ? OperationResult.Success() : OperationResult.Unauthorized("Invalid token");

    private Task NotifyCalendarChangedAsync(int productId, int? eventId, string action, CancellationToken cancellationToken)
        => _realtimeNotifier?.CalendarChangedAsync(productId, eventId, action, cancellationToken) ?? Task.CompletedTask;

    private static CalendarFilterDto NormalizeFilter(CalendarFilterDto filter)
    {
        filter.View ??= "month";
        return filter;
    }
}
