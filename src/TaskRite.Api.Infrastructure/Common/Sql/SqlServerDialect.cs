namespace TaskRite.Api.Infrastructure.Common.Sql;

internal sealed class SqlServerDialect : SqlDialect
{
    public override DatabaseProvider Provider => DatabaseProvider.SqlServer;
    public override string Hint(string hints) => $" WITH({hints}) ";
    public override string ForUpdate(string? alias = null) => "";
    public override string ForShare(string? alias = null) => "";
    public override string ForUpdateSkipLocked(string? alias = null) => "";
    public override string Top(string count) => $" TOP ({count}) ";
    public override string Limit(string count) => "";
    public override string ReturnIdentity(string column = "Id") => "; SELECT CAST(SCOPE_IDENTITY() AS int);";
    public override string Output(string columns) => $" OUTPUT {columns} ";
    public override string Returning(string columns) => "";
    public override string DateAdd(string unit, string amount, string date) => $"DATEADD({unit},{amount},{date})";
    public override string DateDiff(string unit, string from, string to) => $"DATEDIFF({unit},{from},{to})";
    public override string JsonNumbers(string json) => $"(SELECT CAST(value AS int) AS value FROM OPENJSON({json})) ";
    public override string TryInt(string expression) => $"TRY_CONVERT(int,{expression})";
    public override string VersionText(string column) => $"CONVERT(varchar(18),CONVERT(binary(8),{column}),1)";
}
