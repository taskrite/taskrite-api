using TaskRite.Api.Application.Calendar.Models;

namespace TaskRite.Api.Infrastructure.Calendar;

// Calendar access does not grant task access. Keep event visibility intact while
// removing all task identifiers/metadata which the shared task policy rejected.
public static class CalendarTaskVisibility
{
    public static void Redact(IEnumerable<CalendarEventDto> events, IReadOnlySet<int> readable)
    {
        foreach (var item in events.Where(item => IsHidden(item.RelatedTaskId, readable)))
        {
            item.RelatedTaskId = null;
            item.RelatedTaskTitle = null;
            item.IsTaskBacked = false;
        }
    }

    public static void Redact(IEnumerable<CalendarInvitationDto> invitations, IReadOnlySet<int> readable)
    {
        foreach (var item in invitations.Where(item => IsHidden(item.RelatedTaskId, readable)))
        {
            item.RelatedTaskId = null;
            item.RelatedTaskTitle = null;
        }
    }

    private static bool IsHidden(int? taskId, IReadOnlySet<int> readable) => taskId is not int id || !readable.Contains(id);
}
