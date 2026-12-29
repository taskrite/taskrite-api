using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

/// <summary>
/// What the delivery control batch needs beyond <see cref="SqlDialect"/>: temporary tables, joins to a correlated
/// subquery and a flag that later steps can compare with 0 and 1.
/// </summary>
internal sealed class DeliverySqlPieces(SqlDialect dialect)
{
    private readonly bool _postgreSql = dialect.Provider == DatabaseProvider.PostgreSql;

    public SqlDialect Dialect => dialect;

    /// <summary>Starts a query whose rows become a temporary table. Pair it with <see cref="Into"/> after the select list.</summary>
    public string Create(string table) => _postgreSql ? $"CREATE TEMP TABLE {table} AS " : "";
    public string Into(string table) => _postgreSql ? "" : $" INTO #{table}";
    public string Table(string table) => _postgreSql ? table : "#" + table;

    // SQL Server only: APPLY, which PostgreSQL calls LATERAL.
    public string OuterApply => _postgreSql ? "LEFT JOIN LATERAL" : "OUTER APPLY";
    public string OuterApplyEnd => _postgreSql ? " ON true" : "";
    public string CrossApply => _postgreSql ? "CROSS JOIN LATERAL" : "CROSS APPLY";

    // PostgreSQL does not compare its bit type with numbers.
    public string Flag => _postgreSql ? "dbo.flag" : "bit";

    /// <summary>Whole minutes between two times, rounded down; seconds as bigint because a due date can be far away.</summary>
    public string Minutes(string from, string to) => $"CAST(FLOOR({Seconds(from, to)}/60.0) AS int)";

    public string Seconds(string from, string to) => _postgreSql
        ? $"CAST(EXTRACT(epoch FROM date_trunc('second',{to})-date_trunc('second',{from})) AS bigint)"
        // SQL Server only: DATEDIFF_BIG.
        : $"DATEDIFF_BIG(second,{from},{to})";

    /// <summary>The rows of @Policies.</summary>
    public string Policies => _postgreSql
        ? """json_to_recordset(CAST(@Policies AS json)) AS policy("Priority" text,"FirstResponseMinutes" int,"ResolutionMinutes" int)"""
        // SQL Server only: OPENJSON.
        : "OPENJSON(@Policies) WITH (\"Priority\" nvarchar(64),\"FirstResponseMinutes\" int,\"ResolutionMinutes\" int)";
}
