using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Npgsql;

namespace TaskRite.Api.Infrastructure.Common.Sql.PostgreSql;

internal sealed partial class PostgreSqlCommand(PostgreSqlConnection connection, NpgsqlCommand inner) : DbCommand
{
    private PostgreSqlTransaction? _transaction;

    [AllowNull]
    public override string CommandText { get => inner.CommandText; set => inner.CommandText = WithoutEmptyLists(value ?? ""); }
    public override int CommandTimeout { get => inner.CommandTimeout; set => inner.CommandTimeout = value; }
    public override CommandType CommandType { get => inner.CommandType; set => inner.CommandType = value; }
    public override bool DesignTimeVisible { get => inner.DesignTimeVisible; set => inner.DesignTimeVisible = value; }
    public override UpdateRowSource UpdatedRowSource { get => inner.UpdatedRowSource; set => inner.UpdatedRowSource = value; }

    // Dapper writes "IN @ids" as "IN (@ids1,@ids2)" for every connection it does not know as Npgsql's own.
    protected override DbConnection? DbConnection
    {
        get => connection;
        set
        {
            if (!ReferenceEquals(value, connection))
                throw new NotSupportedException("A command stays with the connection that created it.");
        }
    }

    protected override DbParameterCollection DbParameterCollection => inner.Parameters;

    protected override DbTransaction? DbTransaction
    {
        get => _transaction;
        set
        {
            _transaction = (PostgreSqlTransaction?)value;
            inner.Transaction = _transaction?.Inner;
        }
    }

    protected override DbParameter CreateDbParameter() => new NpgsqlParameter();
    public override void Cancel() => inner.Cancel();
    public override void Prepare() => inner.Prepare();

    public override int ExecuteNonQuery()
    {
        AdaptParameters();
        return inner.ExecuteNonQuery();
    }

    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        AdaptParameters();
        return inner.ExecuteNonQueryAsync(cancellationToken);
    }

    // Through the reader, so that a scalar is converted the same way as a column.
    public override object? ExecuteScalar()
    {
        using var reader = ExecuteDbDataReader(CommandBehavior.Default);
        return reader.Read() && reader.FieldCount > 0 ? reader.GetValue(0) : null;
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        await using var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken);
        return await reader.ReadAsync(cancellationToken) && reader.FieldCount > 0 ? reader.GetValue(0) : null;
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        AdaptParameters();
        return new PostgreSqlDataReader(inner.ExecuteReader(behavior));
    }

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        AdaptParameters();
        return new PostgreSqlDataReader(await inner.ExecuteReaderAsync(behavior, cancellationToken));
    }

    /// <summary>
    /// Sends values the way SqlClient does: a bool as 0 or 1, a DateTime as it reads on the clock whatever its kind,
    /// and a DateTimeOffset with any offset.
    /// </summary>
    private void AdaptParameters()
    {
        foreach (NpgsqlParameter parameter in inner.Parameters)
        {
            switch (parameter.Value)
            {
                case bool flag:
                    parameter.Value = (short)(flag ? 1 : 0);
                    parameter.DbType = DbType.Int16;
                    break;
                case DateTime time:
                    parameter.Value = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
                    parameter.DbType = DbType.DateTime2;
                    break;
                case DateTimeOffset moment:
                    parameter.Value = moment.ToUniversalTime();
                    break;
                case null or DBNull when parameter.DbType == DbType.Boolean:
                    parameter.DbType = DbType.Int16;
                    break;
                case null or DBNull when parameter.DbType == DbType.DateTime:
                    parameter.DbType = DbType.DateTime2;
                    break;
            }
        }
    }

    /// <summary>
    /// Dapper replaces an empty list by a subquery without rows, whose column PostgreSQL takes for text. An empty
    /// array has the type of what it is compared with.
    /// </summary>
    private static string WithoutEmptyLists(string sql) => EmptyList().Replace(sql, match => match.Groups["not"].Success ? "<> ALL('{}')" : "= ANY('{}')");

    [GeneratedRegex(@"(?<not>\bNOT\s+)?\bIN\s*\(SELECT @\w+ WHERE 1 = 0\)", RegexOptions.IgnoreCase)]
    private static partial Regex EmptyList();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
