using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Auth;

internal static class LoginOtpStorageSchema
{
    // Catalog-only probe: never DDL, no plaintext read and no legacy fallback.
    internal static async Task RequireAsync(DbConnection connection, DbTransaction? transaction, CancellationToken ct)
    {
        if (connection.Dialect().Provider == DatabaseProvider.PostgreSql)
        {
            if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition(PostgreSqlReady, transaction: transaction, cancellationToken: ct)))
                throw NotReady();
            return;
        }

        // SQL Server only: databases that were not created by the migrator can differ in every detail.
        var columns = (await connection.QueryAsync<Column>(new CommandDefinition("""
            SELECT c.name Name, TYPE_NAME(c.system_type_id) Type, c.max_length Length, c.is_nullable Nullable
            FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.Login_OTP_Tokens',N'U')
            """, transaction: transaction, cancellationToken: ct))).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        bool ColumnIs(string name, string type, int length, bool nullable) => columns.TryGetValue(name, out var column)
            && column.Type == type && column.Length == length && column.Nullable == nullable;
        if (!columns.TryGetValue("Code", out var code) || !code.Nullable ||
            !ColumnIs("CodeVerifier", "binary", 32, true) || !ColumnIs("VerifierKeyId", "varchar", 24, true) ||
            !ColumnIs("Purpose", "varchar", 16, true) || !ColumnIs("AuthSecurityVersion", "bigint", 8, true) ||
            !ColumnIs("FailedAttempts", "int", 4, false) || !ColumnIs("MaxAttempts", "int", 4, false))
            throw NotReady();
        // SQL Server only: see above.
        var checks = await connection.QueryAsync<Check>(new CommandDefinition("""
            SELECT name Name, definition Definition FROM sys.check_constraints
            WHERE parent_object_id=OBJECT_ID(N'dbo.Login_OTP_Tokens') AND is_disabled=0 AND is_not_trusted=0
            """, transaction: transaction, cancellationToken: ct));
        static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c) && c != '(' && c != ')')).ToUpperInvariant();
        if (!checks.Any(c => c.Name == "CK_LoginOtp_NoPlaintext" && Compact(c.Definition) == "[CODE]ISNULL"))
            throw NotReady();
        // SQL Server only: see above.
        var indexes = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(DISTINCT keyColumn.name) FROM sys.indexes i
            JOIN sys.index_columns keyIndex ON keyIndex.object_id=i.object_id AND keyIndex.index_id=i.index_id AND keyIndex.key_ordinal=1
            JOIN sys.columns keyColumn ON keyColumn.object_id=keyIndex.object_id AND keyColumn.column_id=keyIndex.column_id
            WHERE i.object_id=OBJECT_ID(N'dbo.Login_OTP_Tokens') AND i.is_unique=1 AND i.is_disabled=0
              AND i.has_filter=1 AND REPLACE(REPLACE(REPLACE(i.filter_definition,' ',''),'(',''),')','')=N'[Is_Used]=0'
              AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=1
              AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
                WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name IN(N'User_ID',N'Temp_Token'))
            """, transaction: transaction, cancellationToken: ct));
        if (indexes < 2)
            throw NotReady();
    }

    // The migrator creates the whole PostgreSQL schema, so the rules that keep codes secret and single-use are enough.
    private const string PostgreSqlReady = """
        SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM pg_constraint
              WHERE conrelid=to_regclass('dbo.login_otp_tokens') AND conname='ck_loginotp_noplaintext' AND convalidated)
          AND (SELECT COUNT(*) FROM pg_index i JOIN pg_class c ON c.oid=i.indexrelid
              WHERE i.indrelid=to_regclass('dbo.login_otp_tokens') AND i.indisunique AND i.indisvalid AND i.indpred IS NOT NULL
                AND c.relname IN ('ux_login_otp_tokens_temp_token_active','ux_loginotp_oneactiveuser'))=2
        THEN 1 ELSE 0 END AS bit)
        """;

    private static InvalidOperationException NotReady() => new("Login OTP storage schema is not ready. Apply the separately approved verifier migration; plaintext fallback is forbidden.");
    private sealed class Column { public string Name { get; set; } = ""; public string Type { get; set; } = ""; public int Length { get; set; } public bool Nullable { get; set; } }
    private sealed class Check { public string Name { get; set; } = ""; public string Definition { get; set; } = ""; }
}
