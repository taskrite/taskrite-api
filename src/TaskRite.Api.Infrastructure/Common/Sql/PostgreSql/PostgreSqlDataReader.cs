using System.Collections;
using System.Data;
using System.Data.Common;
using Npgsql;

namespace TaskRite.Api.Infrastructure.Common.Sql.PostgreSql;

/// <summary>Shows values in the types SqlClient uses. The schema uses smallint for 0/1 columns only.</summary>
internal sealed class PostgreSqlDataReader(NpgsqlDataReader inner) : DbDataReader
{
    public override int Depth => inner.Depth;
    public override int FieldCount => inner.FieldCount;
    public override bool HasRows => inner.HasRows;
    public override bool IsClosed => inner.IsClosed;
    public override int RecordsAffected => inner.RecordsAffected;
    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));

    // int2 for columns, bit for CAST(… AS bit), bool for PostgreSQL's own functions.
    public override Type GetFieldType(int ordinal) => inner.GetPostgresType(ordinal).InternalName switch
    {
        "int2" or "bit" or "bool" => typeof(bool),
        "timestamptz" => typeof(DateTimeOffset),
        "date" => typeof(DateTime),
        "time" => typeof(TimeSpan),
        _ => inner.GetFieldType(ordinal)
    };

    public override object GetValue(int ordinal)
    {
        if (inner.IsDBNull(ordinal))
            return DBNull.Value;
        var type = GetFieldType(ordinal);
        if (type == typeof(bool))
            return GetBoolean(ordinal);
        if (type == typeof(DateTimeOffset))
            return inner.GetFieldValue<DateTimeOffset>(ordinal);
        if (type == typeof(DateTime))
            return inner.GetFieldValue<DateTime>(ordinal);
        return type == typeof(TimeSpan) ? inner.GetFieldValue<TimeSpan>(ordinal) : inner.GetValue(ordinal);
    }

    public override T GetFieldValue<T>(int ordinal)
        => typeof(T) == typeof(bool) || typeof(T) == typeof(object) ? (T)GetValue(ordinal) : inner.GetFieldValue<T>(ordinal);

    public override int GetValues(object[] values)
    {
        var count = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < count; i++)
            values[i] = GetValue(i);
        return count;
    }

    public override bool GetBoolean(int ordinal) => inner.GetFieldType(ordinal) == typeof(short) ? inner.GetInt16(ordinal) != 0 : inner.GetBoolean(ordinal);

    public override bool Read() => inner.Read();
    public override Task<bool> ReadAsync(CancellationToken cancellationToken) => inner.ReadAsync(cancellationToken);
    public override bool NextResult() => inner.NextResult();
    public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => inner.NextResultAsync(cancellationToken);
    public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
    public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken) => inner.IsDBNullAsync(ordinal, cancellationToken);

    public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
    public override char GetChar(int ordinal) => inner.GetChar(ordinal);
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
    public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
    public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
    public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
    public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
    public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
    public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
    public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
    public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
    public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
    public override string GetName(int ordinal) => inner.GetName(ordinal);
    public override int GetOrdinal(string name) => inner.GetOrdinal(name);
    public override string GetString(int ordinal) => inner.GetString(ordinal);
    public override IEnumerator GetEnumerator() => new DbEnumerator(this);
    public override DataTable? GetSchemaTable() => inner.GetSchemaTable();

    public override void Close() => inner.Close();
    public override Task CloseAsync() => inner.CloseAsync();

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
