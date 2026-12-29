using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Infrastructure.Common.Sql;

/// <summary>
/// Short-lived challenge expiries (login OTP, recovery code, reset token) are written from the database clock, the
/// same clock their <c>Expires_At &gt; …</c> predicates read. Callers still pass an absolute Turkey-time expiry; only
/// its distance from the application's own <see cref="TurkeyTime.Now"/> is used, so an application host whose clock
/// or time-zone data disagrees with the database server cannot make a fresh code look expired (or long-lived).
/// </summary>
internal static class TurkeySqlTime
{
    // Türkiye keeps a fixed offset, see TurkeyTime.CurrentOffset. This text runs on both databases.
    public const string Now = "CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(),'+03:00') AS datetime2)";

    /// <summary>SQL expression for "now + @{parameterName} milliseconds" on the database clock.</summary>
    public static string After(SqlDialect dialect, string parameterName) => dialect.DateAdd("millisecond", "@" + parameterName, Now);

    // Bounded to ±1 day: these are minutes-long challenges, and DATEADD takes an int.
    public static int Milliseconds(DateTime turkeyExpiry, DateTime? turkeyNow = null)
    {
        var ttl = turkeyExpiry - (turkeyNow ?? TurkeyTime.Now);
        return (int)Math.Clamp(ttl.TotalMilliseconds, -TimeSpan.FromDays(1).TotalMilliseconds, TimeSpan.FromDays(1).TotalMilliseconds);
    }
}
