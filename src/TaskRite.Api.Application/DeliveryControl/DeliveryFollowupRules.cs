using TaskRite.Api.Application.DeliveryControl.Models;

namespace TaskRite.Api.Application.DeliveryControl;

/// <summary>Who may do what with a follow-up, and when. A broken rule becomes a <see cref="DeliveryFollowupException"/> with its HTTP status.</summary>
public static class DeliveryFollowupRules
{
    private const int MaxRemindersPerDay = 3;
    private static readonly TimeSpan ReminderCooldown = TimeSpan.FromHours(1);

    public static void ValidateIdentity(string type, int id, Guid operation)
    {
        if (!IsWorkIdentity(type, id) || operation == Guid.Empty)
            throw new DeliveryFollowupException(400, "invalid_followup_request");
    }

    public static void ValidateWork(string type, int id)
    {
        if (!IsWorkIdentity(type, id))
            throw new DeliveryFollowupException(400, "invalid_work_identity");
    }

    public static void Authorize(DeliveryFollowup row, int userId, string action)
    {
        var allowed = action == "answer" ? row.RequestedToUserId == userId : row.RequestedByUserId == userId;
        if (!allowed)
            throw new DeliveryFollowupException(404, "followup_not_found");
    }

    public static void RequirePending(DeliveryFollowup row)
    {
        if (row.Status != "awaitingResponse")
            throw new DeliveryFollowupException(409, "followup_not_pending");
    }

    public static void RequireReminder(DeliveryFollowup row, DateTimeOffset now, int remindersLastDay)
    {
        RequirePending(row);
        if (now - (row.LastReminderAt ?? row.RequestedAt) < ReminderCooldown || remindersLastDay >= MaxRemindersPerDay)
            throw new DeliveryFollowupException(429, "followup_reminder_cooldown");
    }

    private static bool IsWorkIdentity(string type, int id) => type is "Task" or "Ticket" && id > 0;
}
