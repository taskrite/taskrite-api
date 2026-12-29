using System.Data;
using System.Data.Common;
using System.Net.Mail;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Infrastructure.Common.Sql;

internal readonly record struct StoredText(string Table, string Column, string? Value, string Label, bool IsEmail = false);

/// <summary>
/// Refuses text that the target column would cut off or change. SQL Server databases differ in column type, length and
/// collation, so the real column is asked instead of assuming nvarchar.
/// </summary>
internal static class SqlTextStorage
{
    public static async Task RequireAsync(DbConnection connection, IDbTransaction? transaction, CancellationToken ct, params StoredText[] values)
    {
        foreach (var text in values)
        {
            if (text.IsEmail && !IsPlainEmailAddress(text.Value))
                throw new StorageValidationException("Email is invalid.");
            var column = await ReadColumnAsync(connection, transaction, text, ct)
                ?? throw new InvalidOperationException("Required text storage metadata is unavailable.");
            if (text.Value == null)
            {
                if (!column.Nullable)
                    throw new StorageValidationException(text.Label + " is required.");
                continue;
            }

            var requiredBytes = column.TypeName is "nvarchar" or "nchar"
                ? (long)text.Value.Length * 2
                : await RequireSingleByteRoundTripAsync(connection, transaction, column, text, ct);
            if (column.MaxBytes != UnlimitedLength && requiredBytes > column.MaxBytes)
                throw new StorageValidationException(text.Label + " exceeds the current database capacity.");
        }
    }

    public static Task UserAsync(DbConnection connection, IDbTransaction? transaction, string username, string name, string surname, string email, string passwordHash, CancellationToken ct)
    {
        var fullName = string.Join(' ', new[] { name, surname }.Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
        return RequireAsync(connection, transaction, ct,
            new StoredText("dbo.Users", "Username", username, "Username"),
            new StoredText("dbo.Users", "Name", name, "Name"),
            new StoredText("dbo.Users", "Surname", surname, "Surname"),
            new StoredText("dbo.Users", "Mail", email, "Email", IsEmail: true),
            new StoredText("dbo.Users", "Password", passwordHash, "Credential"),
            new StoredText("dbo.User_Profiles", "Name", name, "Name"),
            new StoredText("dbo.User_Profiles", "Surname", surname, "Surname"),
            new StoredText("dbo.User_Profiles", "Mail", email, "Email", IsEmail: true),
            new StoredText("dbo.Principals", "Display_Name", fullName.Length > 0 ? fullName : username, "Display name"));
    }

    // sys.columns.max_length of varchar(max) and nvarchar(max).
    private const int UnlimitedLength = -1;

    private const string SqlServerColumnSql = """
        SELECT TYPE_NAME(system_type_id) AS TypeName,max_length AS MaxBytes,collation_name AS Collation,is_nullable AS Nullable
        FROM sys.columns WHERE object_id=OBJECT_ID(@Table) AND name=@Column
        """;

    // PostgreSQL stores every character, like nvarchar. Four is what a varchar's type modifier adds to its length.
    private const string PostgreSqlColumnSql = """
        SELECT 'nvarchar' AS TypeName,CASE WHEN atttypmod<0 THEN -1 ELSE (atttypmod-4)*2 END AS MaxBytes,CAST(NULL AS text) AS Collation,NOT attnotnull AS Nullable
        FROM pg_attribute WHERE attrelid=to_regclass(lower(@Table)) AND attname=lower(@Column) AND NOT attisdropped
        """;

    private static bool IsPlainEmailAddress(string? value)
        => MailAddress.TryCreate(value, out var address) && string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase);

    private static Task<Column?> ReadColumnAsync(DbConnection connection, IDbTransaction? transaction, StoredText text, CancellationToken ct)
        => connection.QuerySingleOrDefaultAsync<Column>(new CommandDefinition(
            connection.Dialect().Provider == DatabaseProvider.PostgreSql ? PostgreSqlColumnSql : SqlServerColumnSql,
            new { text.Table, text.Column }, transaction, cancellationToken: ct));

    /// <summary>Converts the value to the column's code page and back; returns its size there when nothing was lost.</summary>
    private static async Task<long> RequireSingleByteRoundTripAsync(DbConnection connection, IDbTransaction? transaction, Column column, StoredText text, CancellationToken ct)
    {
        if (column.TypeName is not ("varchar" or "char") || string.IsNullOrEmpty(column.Collation) || !Regex.IsMatch(column.Collation, "^[A-Za-z0-9_]+$"))
            throw new InvalidOperationException("Unsupported text storage contract.");
        // Only a catalog-sourced collation is interpolated. Submitted values remain parameters.
        var converted = await connection.QuerySingleAsync<RoundTrip>(new CommandDefinition($@"
                SELECT CONVERT(nvarchar(max),CONVERT(varchar(max),@Value COLLATE {column.Collation}) COLLATE {column.Collation}) AS Value,
                       DATALENGTH(CONVERT(varchar(max),@Value COLLATE {column.Collation})) AS Bytes",
            new { text.Value }, transaction, cancellationToken: ct));
        if (!string.Equals(converted.Value, text.Value, StringComparison.Ordinal))
            throw new StorageValidationException(text.Label + " contains characters unsupported by the current database.");
        return converted.Bytes;
    }

    private sealed class Column
    {
        public string TypeName { get; set; } = "";
        public int MaxBytes { get; set; }
        public string? Collation { get; set; }
        public bool Nullable { get; set; }
    }

    private sealed class RoundTrip
    {
        public string Value { get; set; } = "";
        public long Bytes { get; set; }
    }
}
