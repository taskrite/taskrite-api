using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;
using Xunit;

namespace TaskRite.Api.Tests;

// Production regression: the API host reported UTC for Türkiye, so OTP/recovery expiries were written three hours
// behind the SQL "Turkey Standard Time" clock and every fresh code was rejected as expired.
public sealed class TurkeyTimeZoneFallbackTests
{
    private static readonly DateTime UtcNow = new(2026, 11, 28, 13, 4, 0, DateTimeKind.Utc);

    [Fact]
    public void Host_zone_reporting_utc_falls_back_to_fixed_plus_three()
    {
        var (zone, system) = TurkeyTime.Resolve("Europe/Istanbul", _ => TimeZoneInfo.Utc, UtcNow);
        Assert.False(system);
        Assert.Equal(TimeSpan.FromHours(3), zone.GetUtcOffset(UtcNow));
        Assert.Equal(new DateTime(2026, 11, 28, 16, 4, 0), TimeZoneInfo.ConvertTimeFromUtc(UtcNow, zone));
    }

    [Fact]
    public void Missing_host_zone_falls_back_instead_of_failing()
    {
        var (zone, system) = TurkeyTime.Resolve("Europe/Istanbul", id => throw new TimeZoneNotFoundException(id), UtcNow);
        Assert.False(system);
        Assert.Equal(TimeSpan.FromHours(3), zone.GetUtcOffset(UtcNow));
    }

    [Fact]
    public void Correct_host_zone_is_kept()
    {
        var plusThree = TimeZoneInfo.CreateCustomTimeZone("synthetic-istanbul", TimeSpan.FromHours(3), "synthetic", "synthetic");
        var (zone, system) = TurkeyTime.Resolve("Europe/Istanbul", _ => plusThree, UtcNow);
        Assert.True(system);
        Assert.Same(plusThree, zone);
    }

    [Fact]
    public void Process_zone_is_plus_three_now()
        => Assert.Equal(TimeSpan.FromHours(3), TurkeyTime.Zone.GetUtcOffset(DateTime.UtcNow));

    [Fact]
    public void Challenge_expiry_is_sent_to_sql_as_a_duration_from_the_application_clock()
    {
        var appNow = new DateTime(2026, 11, 28, 13, 4, 0); // a host three hours behind still yields five minutes
        Assert.Equal(300_000, TurkeySqlTime.Milliseconds(appNow.AddMinutes(5), appNow));
        Assert.Equal(-60_000, TurkeySqlTime.Milliseconds(appNow.AddMinutes(-1), appNow));
        Assert.Equal((int)TimeSpan.FromDays(1).TotalMilliseconds, TurkeySqlTime.Milliseconds(appNow.AddYears(5), appNow));
        Assert.Equal("DATEADD(millisecond,@ttlMs," + TurkeySqlTime.Now + ")", TurkeySqlTime.After(SqlDialect.SqlServer, "ttlMs"));
    }
}
