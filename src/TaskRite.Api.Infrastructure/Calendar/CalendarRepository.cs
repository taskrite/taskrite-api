using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calendar;

/// <summary>Calendar storage. The other partial files hold access checks, events, participants, agenda and reminders.</summary>
public sealed partial class CalendarRepository : ICalendarRepository
{
    private readonly TaskRiteDatabase _database;
    private readonly ILogger<CalendarRepository>? _logger;
    private readonly InstallationTimeZone _timeZone;

    public CalendarRepository(IConfiguration configuration, ILogger<CalendarRepository>? logger = null)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
        _timeZone = InstallationTimeZone.From(configuration);
    }

    /// <summary>For LIKE … ESCAPE '~'. A bracket starts a character class on SQL Server only, so it stands for itself.</summary>
    private static string? ContainsPattern(string? search)
        => string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim().Replace("~", "~~").Replace("[", "~[")}%";
}
