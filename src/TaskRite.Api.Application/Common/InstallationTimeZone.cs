using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.Common;

/// <summary>
/// The time zone this installation works in. It decides which calendar day it is: "due today", dashboard days, sprint
/// days and the times written into e-mails. It does not change how moments are stored, see <see cref="TurkeyTime"/>.
/// </summary>
public sealed class InstallationTimeZone
{
    public const string Setting = "Installation:TimeZone";

    public static readonly InstallationTimeZone Utc = Find("UTC")!;

    private readonly TimeZoneInfo _zone;

    private InstallationTimeZone(TimeZoneInfo zone, string id, string windowsId)
    {
        _zone = zone;
        Id = id;
        WindowsId = windowsId;
    }

    /// <summary>The IANA name, for example America/New_York. PostgreSQL and browsers know this one.</summary>
    public string Id { get; }

    /// <summary>The name SQL Server knows, for example Eastern Standard Time.</summary>
    public string WindowsId { get; }

    /// <summary>The clock on the wall in this zone.</summary>
    public DateTime Now => FromUtc(DateTime.UtcNow);

    public static InstallationTimeZone From(IConfiguration configuration)
    {
        var value = configuration[Setting];
        if (string.IsNullOrWhiteSpace(value))
            return Utc;
        return Find(value) ?? throw new InvalidOperationException(
            $"{Setting} must be a time zone name such as Europe/Berlin or America/New_York; \"{value}\" is not known.");
    }

    /// <summary>Accepts IANA and Windows names. Null when the name is unknown.</summary>
    public static InstallationTimeZone? Find(string name)
    {
        name = name.Trim();
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone))
            return null;
        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(name, out var windowsId))
            return new(zone, name, windowsId);
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(name, out var ianaId) ? new(zone, ianaId, name) : null;
    }

    public DateTime FromUtc(DateTime utc)
        => Wall(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone));

    /// <summary>A moment as the business columns store it, on the clock of this zone.</summary>
    public DateTime FromStored(DateTime stored) => FromUtc(TurkeyTime.ToOffset(stored).UtcDateTime);

    /// <summary>A client's value on the clock of this zone. A value without an offset already is.</summary>
    public DateTime ToWallTime(DateTime value) => value.Kind == DateTimeKind.Unspecified ? value : FromUtc(value.ToUniversalTime());

    /// <summary>A client's value as the business columns store it. A value without an offset is read on this zone's clock.</summary>
    public DateTime ToStored(DateTime value) => TurkeyTime.ToWallTime(ToUtc(value));

    public DateTime ToUtc(DateTime value)
    {
        if (value.Kind != DateTimeKind.Unspecified)
            return value.ToUniversalTime();
        // A clock change can skip a time, in some countries midnight: the day then starts when the clock resumes.
        while (_zone.IsInvalidTime(value))
            value = value.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(value, _zone);
    }

    private static DateTime Wall(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
}
