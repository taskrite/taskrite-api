using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class InstallationTimeZoneTests
{
    private static InstallationTimeZone From(string? value) => InstallationTimeZone.From(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [InstallationTimeZone.Setting] = value }).Build());

    [Theory]
    [InlineData(null, "UTC", "UTC")]
    [InlineData(" ", "UTC", "UTC")]
    [InlineData("America/New_York", "America/New_York", "Eastern Standard Time")]
    [InlineData("Turkey Standard Time", "Europe/Istanbul", "Turkey Standard Time")]
    public void Both_kinds_of_names_are_known(string? value, string id, string windowsId)
    {
        var zone = From(value);
        Assert.Equal((id, windowsId), (zone.Id, zone.WindowsId));
    }

    [Fact]
    public void An_unknown_name_stops_the_start()
        => Assert.Contains("Mars/Base", Assert.Throws<InvalidOperationException>(() => From("Mars/Base")).Message);

    [Fact]
    public void Moments_follow_daylight_saving_time_and_return_unchanged()
    {
        var zone = From("America/New_York");
        // Stored on the clock of UTC+03:00: seven hours ahead in summer, eight in winter.
        Assert.Equal(new DateTime(2026, 7, 1, 17, 0, 0), zone.ToStored(new(2026, 7, 1, 10, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 1, 18, 0, 0), zone.ToStored(new(2026, 12, 1, 10, 0, 0)));
        Assert.Equal(new DateTime(2026, 7, 1, 10, 0, 0), zone.FromStored(new(2026, 7, 1, 17, 0, 0)));
    }

    [Fact]
    public void A_day_without_midnight_starts_when_the_clock_resumes()
    {
        // Santiago moved its clock from 00:00 to 01:00 on 7 September 2025; the offset was then UTC-03:00.
        Assert.Equal(new DateTime(2025, 9, 7, 4, 0, 0), From("America/Santiago").ToUtc(new(2025, 9, 7)));
    }
}
