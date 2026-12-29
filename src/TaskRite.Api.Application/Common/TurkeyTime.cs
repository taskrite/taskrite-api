namespace TaskRite.Api.Application.Common;

/// <summary>Legacy business columns contain Turkey wall time; UTC infrastructure columns stay UTC.</summary>
public static class TurkeyTime
{
    // Türkiye has kept a fixed UTC+03:00 offset with no daylight saving time since September 2016.
    public static readonly TimeSpan CurrentOffset = TimeSpan.FromHours(3);

    private static readonly (TimeZoneInfo Zone, bool UsesSystemZone) Resolved = Resolve(
        OperatingSystem.IsWindows() ? "Turkey Standard Time" : "Europe/Istanbul",
        TimeZoneInfo.FindSystemTimeZoneById,
        DateTime.UtcNow);

    public static TimeZoneInfo Zone => Resolved.Zone;

    /// <summary>False when the host's time-zone data was missing or wrong and the fixed UTC+03:00 zone is used.</summary>
    public static bool UsesSystemZoneData => Resolved.UsesSystemZone;

    // Unspecified is deliberate: SQL datetime/datetime2 cannot store an offset.
    public static DateTime Now => DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone), DateTimeKind.Unspecified);

    /// <summary>The value as the business columns store it. A value without an offset is already Turkey wall time.</summary>
    public static DateTime ToWallTime(DateTime value) => value.Kind == DateTimeKind.Unspecified
        ? value
        : DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(value, Zone), DateTimeKind.Unspecified);

    public static DateTime? ToWallTime(DateTime? value) => value.HasValue ? ToWallTime(value.Value) : null;

    public static DateTimeOffset ToOffset(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => new DateTimeOffset(value),
        DateTimeKind.Local => new DateTimeOffset(value),
        _ => new DateTimeOffset(value, Zone.GetUtcOffset(value))
    };

    // A host without tz data (for example a slim container image) either cannot find the zone or reports UTC for
    // it. SQL compares these values with SYSUTCDATETIME() AT TIME ZONE 'Turkey Standard Time', so a wrong offset
    // shifts every stored business time by hours (OTP codes were "expired" the moment they were written).
    public static (TimeZoneInfo Zone, bool UsesSystemZone) Resolve(string id, Func<string, TimeZoneInfo> find, DateTime utcNow)
    {
        try
        {
            var zone = find(id);
            if (zone.GetUtcOffset(utcNow) == CurrentOffset)
                return (zone, true);
        }
        catch (TimeZoneNotFoundException) { }
        catch (InvalidTimeZoneException) { }
        return (TimeZoneInfo.CreateCustomTimeZone("Turkey Fixed UTC+03", CurrentOffset, "(UTC+03:00) Türkiye", "Türkiye"), false);
    }
}
