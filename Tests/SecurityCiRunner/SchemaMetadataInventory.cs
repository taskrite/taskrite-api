using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

public static class SchemaMetadataInventory
{
    public static async Task<Dictionary<string, object>> ReadAsync(SqlConnection c, Action guard)
    {
        var result = new Dictionary<string, object>();
        async Task<List<Dictionary<string, object?>>> Read(string sql)
        {
            guard();
            await using var cmd = new SqlCommand(sql, c) { CommandTimeout = 120 };
            await using var r = await cmd.ExecuteReaderAsync();
            var rows = new List<Dictionary<string, object?>>();
            while (await r.ReadAsync())
            {
                var row = new Dictionary<string, object?>();
                for (int i = 0; i < r.FieldCount; i++)
                    row[r.GetName(i)] = r.IsDBNull(i)
                        ? null
                        : r.GetValue(i) is byte[] b ? Convert.ToHexString(b).ToLowerInvariant() : r.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }
        var queries = new Dictionary<string, string>
        {
            ["schemas"] = "SELECT name FROM sys.schemas WHERE principal_id<>0 ORDER BY name",
            ["objects"] = """
                SELECT s.name AS [schema],o.name,o.type,o.type_desc,
                    CONVERT(varchar(64),HASHBYTES('SHA2_256',m.definition),2) AS definitionHash,DATALENGTH(m.definition) AS definitionBytes
                FROM sys.objects o
                JOIN sys.schemas s ON s.schema_id=o.schema_id
                LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id
                WHERE o.is_ms_shipped=0
                ORDER BY s.name,o.name
                """,
            ["columns"] = """
                SELECT s.name AS [schema],t.name AS [table],c.column_id,c.name,ty.name AS [type],c.max_length,c.precision,c.scale,
                    c.is_nullable,c.is_identity,c.is_computed,c.generated_always_type,c.collation_name,
                    CONVERT(varchar(64),HASHBYTES('SHA2_256',dc.definition),2) AS defaultHash,
                    CONVERT(varchar(64),HASHBYTES('SHA2_256',cc.definition),2) AS computedHash,
                    CONVERT(varchar(100),ic.seed_value) AS identitySeed,CONVERT(varchar(100),ic.increment_value) AS identityIncrement
                FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id=t.schema_id
                JOIN sys.columns c ON c.object_id=t.object_id
                JOIN sys.types ty ON ty.user_type_id=c.user_type_id
                LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id
                LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id
                AND cc.column_id=c.column_id
                LEFT JOIN sys.identity_columns ic ON ic.object_id=c.object_id
                AND ic.column_id=c.column_id
                WHERE t.is_ms_shipped=0
                ORDER BY s.name,t.name,c.column_id
                """,
            ["indexes"] = """
                SELECT s.name AS [schema],t.name AS [table],i.name,i.type_desc,i.is_unique,i.is_primary_key,i.is_unique_constraint,
                    i.is_disabled,i.has_filter,CONVERT(varchar(64),HASHBYTES('SHA2_256',i.filter_definition),2) AS filterHash,
                        ic.key_ordinal,
                    ic.is_descending_key,ic.is_included_column,c.name AS [column]
                FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id=t.schema_id
                JOIN sys.indexes i ON i.object_id=t.object_id
                LEFT JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
                LEFT JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
                WHERE t.is_ms_shipped=0
                ORDER BY s.name,t.name,i.index_id,ic.index_column_id
                """,
            ["foreignKeys"] = """
                SELECT s.name AS [schema],t.name AS [table],f.name,c.name AS [column],rs.name AS referencedSchema,
                    rt.name AS referencedTable,
                    rc.name AS referencedColumn,f.delete_referential_action_desc,f.update_referential_action_desc,f.is_disabled,
                        f.is_not_trusted
                FROM sys.foreign_keys f
                JOIN sys.tables t ON t.object_id=f.parent_object_id
                JOIN sys.schemas s ON s.schema_id=t.schema_id
                JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
                JOIN sys.columns c ON c.object_id=k.parent_object_id AND c.column_id=k.parent_column_id
                JOIN sys.tables rt ON rt.object_id=k.referenced_object_id
                JOIN sys.schemas rs ON rs.schema_id=rt.schema_id
                JOIN sys.columns rc ON rc.object_id=k.referenced_object_id AND rc.column_id=k.referenced_column_id
                ORDER BY s.name,t.name,f.name,k.constraint_column_id
                """,
            ["checks"] = """
                SELECT s.name AS [schema],t.name AS [table],cc.name,cc.is_disabled,cc.is_not_trusted,
                    CONVERT(varchar(64),HASHBYTES('SHA2_256',cc.definition),2) AS definitionHash
                FROM sys.check_constraints cc
                JOIN sys.tables t ON t.object_id=cc.parent_object_id
                JOIN sys.schemas s ON s.schema_id=t.schema_id
                ORDER BY s.name,t.name,cc.name
                """,
            ["triggers"] = """
                SELECT s.name AS [schema],o.name AS parentObject,tr.name,tr.is_disabled,tr.is_instead_of_trigger,tr.is_not_for_replication
                FROM sys.triggers tr
                JOIN sys.objects o ON o.object_id=tr.parent_id
                JOIN sys.schemas s ON s.schema_id=o.schema_id
                ORDER BY s.name,o.name,tr.name
                """,
            ["sequences"] = """
                SELECT s.name AS [schema],q.name,TYPE_NAME(q.user_type_id) AS [type],CONVERT(varchar(100),q.start_value) AS startValue,
                    CONVERT(varchar(100),q.increment) AS incrementValue,q.is_cycling,q.is_cached
                FROM sys.sequences q
                JOIN sys.schemas s ON s.schema_id=q.schema_id
                ORDER BY s.name,q.name
                """,
            ["temporalTables"] = """
                SELECT s.name AS [schema],t.name,t.temporal_type_desc,hs.name AS historySchema,ht.name AS historyTable
                FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id=t.schema_id
                LEFT JOIN sys.tables ht ON ht.object_id=t.history_table_id
                LEFT JOIN sys.schemas hs ON hs.schema_id=ht.schema_id
                WHERE t.is_ms_shipped=0
                ORDER BY s.name,t.name
                """
        };
        foreach (var q in queries)
            result[q.Key] = await Read(q.Value);
        var historyShape = await Read(
            "SELECT s.name AS [schema],t.name,c.name AS [column] FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id WHERE t.name LIKE '%Migration%' ORDER BY s.name,t.name,c.column_id");
        result["historyShape"] = historyShape;
        var known = await Read(
            "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.SchemaMigrations',N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SchemaMigrations',N'MigrationId') IS NOT NULL AND COL_LENGTH(N'dbo.SchemaMigrations',N'Checksum') IS NOT NULL THEN 1 ELSE 0 END AS int) AS present");
        if (Convert.ToInt32(known[0]["present"]) == 1)
        {
            var history = await Read("SELECT MigrationId,Checksum FROM dbo.SchemaMigrations ORDER BY MigrationId");
            bool safe = history.All(x => Regex.IsMatch(x["MigrationId"]?.ToString() ?? "", @"\A[0-9]{4}_[A-Za-z0-9_.-]+\z")
                && Regex.IsMatch(x["Checksum"]?.ToString() ?? "", @"\A[0-9a-fA-F]{64}\z"));
            result["migrationHistory"] = safe ? history : new { status = "NONSTANDARD_CONTENT_OMITTED", count = history.Count };
        }
        return result;
    }
}
