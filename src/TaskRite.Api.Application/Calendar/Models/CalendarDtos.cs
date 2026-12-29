namespace TaskRite.Api.Application.Calendar.Models;

public sealed class CreateCalendarEventDto
{
    public int ProductId { get; set; }
    public int? DepartmentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime StartDateTime { get; set; }
    public DateTime EndDateTime { get; set; }
    public bool AllDay { get; set; }
    public string EventType { get; set; } = "Meeting";
    public string Visibility { get; set; } = "Private";
    public int? RelatedTaskId { get; set; }
    public string? Location { get; set; }
    public string? MeetingUrl { get; set; }
    public List<int> ParticipantUserIds { get; set; } = new();
    public int? ReminderMinutes { get; set; }
    public string? Color { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? RecurrenceRule { get; set; }
}

public sealed class UpdateCalendarEventDto
{
    public int? DepartmentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime StartDateTime { get; set; }
    public DateTime EndDateTime { get; set; }
    public bool AllDay { get; set; }
    public string EventType { get; set; } = "Meeting";
    public string Visibility { get; set; } = "Private";
    public int? RelatedTaskId { get; set; }
    public string? Location { get; set; }
    public string? MeetingUrl { get; set; }
    public List<int> ParticipantUserIds { get; set; } = new();
    public int? ReminderMinutes { get; set; }
    public string? Color { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? RecurrenceRule { get; set; }
}

public class CalendarEventDto
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public int OwnerUserId { get; set; }
    public int? DepartmentId { get; set; }
    public int? RelatedTaskId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime StartDateTime { get; set; }
    public DateTime EndDateTime { get; set; }
    public bool AllDay { get; set; }
    public string EventType { get; set; } = "Meeting";
    public string Visibility { get; set; } = "Private";
    public string? Location { get; set; }
    public string? MeetingUrl { get; set; }
    public int? ReminderMinutes { get; set; }
    public string? Color { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? OwnerName { get; set; }
    public string? RelatedTaskTitle { get; set; }
    public bool IsOwner { get; set; }
    public bool IsInvited { get; set; }
    public string? InvitationStatus { get; set; }
    public int ParticipantCount { get; set; }
    public bool IsTaskBacked { get; set; }
}

public sealed class CalendarEventDetailDto : CalendarEventDto
{
    public List<CalendarParticipantDto> Participants { get; set; } = new();
    public List<CalendarEventNoteDto> Notes { get; set; } = new();
    public List<CalendarReminderDto> Reminders { get; set; } = new();
    public string? MeetingNotesSummary { get; set; }
    public bool CanEdit { get; set; }
    public bool CanDelete { get; set; }
}

public sealed class CalendarParticipantDto
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string InvitationStatus { get; set; } = "Pending";
    public bool IsOrganizer { get; set; }
    public DateTime? RespondedAt { get; set; }
}

public sealed class CalendarEventNoteDto
{
    public int Id { get; set; }
    public int AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class CalendarReminderDto
{
    public int Id { get; set; }
    public int ReminderMinutes { get; set; }
}

public sealed class CalendarInvitationDto
{
    public int EventId { get; set; }
    public int ParticipantId { get; set; }
    public string InvitationStatus { get; set; } = "Pending";
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime StartDateTime { get; set; }
    public DateTime EndDateTime { get; set; }
    public bool AllDay { get; set; }
    public string EventType { get; set; } = "Meeting";
    public string Visibility { get; set; } = "Private";
    public string? SenderName { get; set; }
    public string? Location { get; set; }
    public string? MeetingUrl { get; set; }
    public int? RelatedTaskId { get; set; }
    public string? RelatedTaskTitle { get; set; }
    public string? Priority { get; set; }
}

public sealed class UpdateInvitationStatusDto
{
    public string Status { get; set; } = "Pending";
    public string? ResponseNote { get; set; }
}

public sealed class CalendarFilterDto
{
    public int ProductId { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    /// <summary>The viewer's time zone, for example America/New_York. The installation's when left out.</summary>
    public string? TimeZone { get; set; }
    public bool IncludeMyEvents { get; set; } = true;
    public bool IncludeAssignedTasks { get; set; } = true;
    public bool IncludeDepartmentEvents { get; set; } = true;
    public List<string> Priorities { get; set; } = new();
    public List<string> Statuses { get; set; } = new();
    public List<string> EventTypes { get; set; } = new();
    public string? Search { get; set; }
    public string? View { get; set; }
}

public sealed class SaveCalendarEventNoteDto
{
    public string Note { get; set; } = string.Empty;
}

public sealed class CalendarTaskItemDto
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? ColumnLabel { get; set; }
    public int? AssigneeId { get; set; }
    public string? AssigneeName { get; set; }
}

public sealed class CalendarAgendaItemDto
{
    public string Source { get; set; } = "event";
    public int Id { get; set; }
    public int? RelatedTaskId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime StartDateTime { get; set; }
    public DateTime? EndDateTime { get; set; }
    public bool AllDay { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? Color { get; set; }
    public bool IsTaskBacked { get; set; }
}

public sealed class CalendarWriteResultDto
{
    public int Id { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class CalendarReminderDeliveryDto
{
    public Guid ClaimId { get; set; }
    public Guid NotificationMessageId { get; set; }
    public Guid EmailMessageId { get; set; }
    public long Id { get; set; }
    public int CalendarEventId { get; set; }
    public int ProductId { get; set; }
    public int UserId { get; set; }
    public string DeliveryType { get; set; } = "Reminder";
    public string? RecipientEmail { get; set; }
    public string? RecipientName { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime StartDateTime { get; set; }
    public bool AllDay { get; set; }
    public string? Location { get; set; }
    public string? MeetingUrl { get; set; }
    public int ReminderMinutes { get; set; }
    public DateTime ReminderAtUtc { get; set; }
    public int RetryCount { get; set; }
    public DateTime? NotificationSentAtUtc { get; set; }
    public DateTime? EmailSentAtUtc { get; set; }
}

