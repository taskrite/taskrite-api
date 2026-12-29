using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Infrastructure.Common.Sql;

/// <summary>SQL expressions on the clock of the installation's time zone. They read the clock of the database.</summary>
internal static class InstallationSqlTime
{
    /// <summary>The zone's name as this database knows it.</summary>
    public static string Name(SqlDialect dialect, InstallationTimeZone zone)
        => dialect.Provider == DatabaseProvider.PostgreSql ? zone.Id : zone.WindowsId;

    /// <summary>The zone's name as an SQL text literal.</summary>
    public static string Literal(SqlDialect dialect, InstallationTimeZone zone) => $"'{Name(dialect, zone).Replace("'", "''")}'";

    /// <summary>Today's date.</summary>
    public static string Today(SqlDialect dialect, InstallationTimeZone zone)
        => $"CAST(SYSDATETIMEOFFSET() AT TIME ZONE {Literal(dialect, zone)} AS date)";

    /// <summary>A stored moment on the clock of a zone. <paramref name="zone"/> is a literal or a parameter.</summary>
    public static string FromStored(string moment, string zone)
        => $"CAST(TODATETIMEOFFSET({moment},'+03:00') AT TIME ZONE {zone} AS datetime2)";
}
