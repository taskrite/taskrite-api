namespace TaskRite.Api.Infrastructure.Common.Sql.PostgreSql;

internal sealed class PostgreSqlDialect : SqlDialect
{
    public override DatabaseProvider Provider => DatabaseProvider.PostgreSql;
    public override string Hint(string hints) => " ";
    public override string ForUpdate(string? alias = null) => " FOR UPDATE" + Of(alias);
    public override string ForShare(string? alias = null) => " FOR SHARE" + Of(alias);
    public override string ForUpdateSkipLocked(string? alias = null) => ForUpdate(alias) + " SKIP LOCKED";
    public override string Top(string count) => " ";
    public override string Limit(string count) => $" LIMIT {count}";
    public override string ReturnIdentity(string column = "Id") => $" RETURNING CAST({column} AS integer)";
    public override string Output(string columns) => " ";
    public override string Returning(string columns) => $" RETURNING {columns}";

    public override string DateAdd(string unit, string amount, string date) => $"({date} + ({amount}) * INTERVAL '1 {Known(unit)}')";

    public override string DateDiff(string unit, string from, string to) => Known(unit) switch
    {
        "year" => $"CAST(EXTRACT(year FROM {to}) - EXTRACT(year FROM {from}) AS integer)",
        "month" => $"CAST((EXTRACT(year FROM {to}) - EXTRACT(year FROM {from})) * 12 + EXTRACT(month FROM {to}) - EXTRACT(month FROM {from}) AS integer)",
        "day" => $"(CAST({to} AS date) - CAST({from} AS date))",
        var time => $"CAST(EXTRACT(epoch FROM date_trunc('{time}',{to}) - date_trunc('{time}',{from})) / EXTRACT(epoch FROM INTERVAL '1 {time}') AS integer)"
    };

    public override string JsonNumbers(string json) => $"(SELECT CAST(item AS integer) AS value FROM json_array_elements_text(CAST({json} AS json)) AS items(item)) ";

    public override string TryInt(string expression) => $"dbo.try_int(CAST({expression} AS text))";

    public override string VersionText(string column) => $"('0x' || upper(encode({column},'hex')))";

    private static string Of(string? alias) => alias == null ? "" : " OF " + alias;

    private static string Known(string unit) => unit is "year" or "month" or "day" or "hour" or "minute" or "second" or "millisecond"
        ? unit
        : throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unknown date unit.");
}
