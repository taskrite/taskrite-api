using System.Data.Common;
using TaskRite.Api.Infrastructure.Common.Sql.PostgreSql;

namespace TaskRite.Api.Infrastructure.Common.Sql;

/// <summary>
/// The few pieces of SQL that differ between SQL Server and PostgreSQL. Queries are written once, in text both
/// databases accept, and take only these pieces from here. The PostgreSQL schema supplies the SQL Server functions
/// that such texts use, for example SYSUTCDATETIME, LEN and OBJECT_ID.
/// </summary>
public abstract class SqlDialect
{
    public static readonly SqlDialect SqlServer = new SqlServerDialect();
    public static readonly SqlDialect PostgreSql = new PostgreSqlDialect();

    public static SqlDialect For(DatabaseProvider provider) => provider == DatabaseProvider.PostgreSql ? PostgreSql : SqlServer;

    public abstract DatabaseProvider Provider { get; }

    /// <summary>
    /// SQL Server table hints such as <c>UPDLOCK,HOLDLOCK</c>, written after the table and its alias. PostgreSQL
    /// ignores them and locks with <see cref="ForUpdate"/> or <see cref="ForShare"/> at the end of the same query.
    /// Neither locks a row that does not exist yet: where the hint protected a missing row, take a lock from
    /// <see cref="DatabaseLocks"/> or rely on a unique index.
    /// </summary>
    public abstract string Hint(string hints);

    /// <summary>Locks the selected rows on PostgreSQL. Name the table's alias when the query joins other tables.</summary>
    public abstract string ForUpdate(string? alias = null);

    public abstract string ForShare(string? alias = null);

    /// <summary>Like <see cref="ForUpdate"/>, but leaves out rows somebody else has locked (READPAST).</summary>
    public abstract string ForUpdateSkipLocked(string? alias = null);

    /// <summary><c>TOP</c> directly after SELECT. Always pair it with <see cref="Limit"/> at the end of the query.</summary>
    public abstract string Top(string count);

    public abstract string Limit(string count);

    /// <summary>Ends an INSERT so that it returns the generated key as an int.</summary>
    public abstract string ReturnIdentity(string column = "Id");

    /// <summary>
    /// SQL Server's OUTPUT clause, for example <c>inserted.Id, inserted.State</c>. Pair it with <see cref="Returning"/>.
    /// </summary>
    public abstract string Output(string columns);

    /// <summary>PostgreSQL's counterpart of <see cref="Output"/>, at the end of the statement.</summary>
    public abstract string Returning(string columns);

    /// <summary>Adds an amount to a date. The unit is year, month, day, hour, minute, second or millisecond.</summary>
    public abstract string DateAdd(string unit, string amount, string date);

    /// <summary>Counts the unit boundaries between two dates, as DATEDIFF does.</summary>
    public abstract string DateDiff(string unit, string from, string to);

    /// <summary>A subquery that turns a JSON array of numbers into rows: <c>SELECT value FROM …</c>.</summary>
    public abstract string JsonNumbers(string json);

    /// <summary>Text as int, or NULL when it is not a number.</summary>
    public abstract string TryInt(string expression);

    /// <summary>A binary row version as text such as 0x00000000000007D1.</summary>
    public abstract string VersionText(string column);
}

public static class DbConnectionDialectExtensions
{
    public static SqlDialect Dialect(this DbConnection connection)
        => connection is PostgreSqlConnection ? SqlDialect.PostgreSql : SqlDialect.SqlServer;
}
