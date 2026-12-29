using System.Globalization;

namespace TaskRite.Api.Application.TimeEntries;

public static class TimeEntryValidation
{
    // Hours is the authoritative manual duration. Times, if supplied, describe a same-day range.
    // Overnight entries must be split by date until an explicit end-date contract exists.
    public static string? Validate(string? task, string? category, double hours, string? date,
        string? start, string? end, out DateTime entryDate, out TimeSpan? startTime, out TimeSpan? endTime)
    {
        entryDate = default;
        startTime = null;
        endTime = null;
        if (!double.IsFinite(hours) || hours <= 0 || hours > 24)
            return "Hours must be greater than 0 and at most 24";
        if (string.IsNullOrWhiteSpace(task) || string.IsNullOrWhiteSpace(category))
            return "Task and Category are required";
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out entryDate))
            return "Invalid date format (use yyyy-MM-dd)";
        if (string.IsNullOrWhiteSpace(start) && string.IsNullOrWhiteSpace(end))
            return null;
        if (!TryParseTimeOfDay(start, out var startOfWork) || !TryParseTimeOfDay(end, out var endOfWork))
            return "Both times must be valid times of day";
        if (endOfWork <= startOfWork)
            return "End time must be after start time. Split overnight work into separate dates.";
        startTime = startOfWork;
        endTime = endOfWork;
        return null;
    }

    private static bool TryParseTimeOfDay(string? value, out TimeSpan time)
        => TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);
}
