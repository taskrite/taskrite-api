using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace TaskRite.DatabaseMigrator;

// A conservative collision detector, NOT a schema equivalence or data-effect verifier.
// Unknown effects are never certified by this detector for reconciliation.
internal static class MigrationSafety
{
    internal const string LockResource = "TaskRite.DatabaseMigrator.v1";

    internal static async Task AcquireLockAsync(SqlConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0; SELECT @r;";
        cmd.Parameters.AddWithValue("@resource", LockResource);
        if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) < 0)
            throw new InvalidOperationException("Another migration management session holds the database lock.");
    }

    internal static async Task ReleaseLockAsync(SqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
            return;
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "EXEC sys.sp_releaseapplock @Resource=@resource,@LockOwner='Session';";
        cmd.Parameters.AddWithValue("@resource", LockResource);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }

    internal static void ValidateHistory(IReadOnlyList<MigrationFile> files, IReadOnlyDictionary<string, string> applied)
    {
        var known = files.ToDictionary(f => f.MigrationId, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in applied)
        {
            if (!known.TryGetValue(pair.Key, out var file))
                throw new InvalidOperationException($"History migration '{pair.Key}' has no source file; review the complete artifact.");
            MigrationRunner.IsAlreadyApplied(file, applied);
        }
        var last = -1;
        for (var i = 0; i < files.Count; i++)
            if (applied.ContainsKey(files[i].MigrationId))
                last = i;
        for (var i = 0; i <= last; i++)
            if (!applied.ContainsKey(files[i].MigrationId))
                throw new InvalidOperationException($"History gap at '{files[i].MigrationId}'; missing history is not proof of missing schema. Use reconcile dry-run.");
    }

    internal static async Task<HashSet<string>> ReadEffectsAsync(SqlConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION'),0) <> 1
    THROW 50980, 'Database metadata visibility is required; refusing incomplete inventory.', 1;
SELECT 'table:'+s.name+'.'+t.name FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0
UNION ALL SELECT 'column:'+s.name+'.'+t.name+'.'+c.name FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0
UNION ALL SELECT 'index:'+s.name+'.'+t.name+'.'+i.name FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0 AND i.name IS NOT NULL
UNION ALL SELECT 'trigger:'+s.name+'.'+o.name FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id WHERE o.type='TR' AND o.is_ms_shipped=0
UNION ALL SELECT 'module:'+s.name+'.'+o.name FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id WHERE o.type IN ('P','PC','V','FN','TF','IF','FS','FT','SN','SO','SQ','TT') AND o.is_ms_shipped=0;
""";
        var effects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            effects.Add(reader.GetString(0));
        return effects;
    }

    internal static HashSet<string> DeclaredEffects(string sql)
    {
        sql = Regex.Replace(sql, @"--[^\r\n]*", "");
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string name = @"(?:\[?dbo\]?\.)\[?\w+\]?";
        static string Clean(string s) => s.Replace("[", "").Replace("]", "");
        foreach (Match m in Regex.Matches(sql, @"CREATE\s+TABLE\s+(" + name + @")\s*\(", RegexOptions.IgnoreCase))
        {
            var table = Clean(m.Groups[1].Value);
            found.Add("table:" + table);
            var start = m.Index + m.Length;
            var depth = 1;
            var segment = start;
            for (var i = start; i < sql.Length && depth > 0; i++)
            {
                if (sql[i] == '(')
                    depth++;
                else if (sql[i] == ')')
                    depth--;
                if ((sql[i] == ',' && depth == 1) || depth == 0)
                {
                    var declaration = sql[segment..i].Trim();
                    var col = Regex.Match(declaration, @"^\[?(\w+)\]?\s+", RegexOptions.IgnoreCase);
                    if (col.Success && !Regex.IsMatch(col.Groups[1].Value, @"^(CONSTRAINT|PRIMARY|UNIQUE|FOREIGN|CHECK)$", RegexOptions.IgnoreCase))
                        found.Add("column:" + table + "." + col.Groups[1].Value);
                    segment = i + 1;
                }
            }
        }
        foreach (Match m in Regex.Matches(sql, @"ALTER\s+TABLE\s+(" + name + @")\s+ADD\s+\[?(\w+)\]?", RegexOptions.IgnoreCase))
            if (!m.Groups[2].Value.Equals("CONSTRAINT", StringComparison.OrdinalIgnoreCase))
                found.Add("column:" + Clean(m.Groups[1].Value) + "." + m.Groups[2].Value);
        foreach (Match m in Regex.Matches(sql, @"CREATE\s+(?:UNIQUE\s+)?INDEX\s+\[?(\w+)\]?\s+ON\s+(" + name + @")", RegexOptions.IgnoreCase))
            found.Add("index:" + Clean(m.Groups[2].Value) + "." + m.Groups[1].Value);
        foreach (Match m in Regex.Matches(sql, @"CREATE\s+(?:OR\s+ALTER\s+)?TRIGGER\s+(" + name + @")", RegexOptions.IgnoreCase))
            found.Add("trigger:" + Clean(m.Groups[1].Value));
        return found;
    }

    internal static void ValidatePendingEffects(IReadOnlyList<MigrationFile> files, IReadOnlyDictionary<string, string> applied, HashSet<string> current)
    {
        if (applied.Count == 0 && current.Any(e => !e.Equals("table:dbo.SchemaMigrations", StringComparison.OrdinalIgnoreCase)
            && !e.StartsWith("column:dbo.SchemaMigrations.", StringComparison.OrdinalIgnoreCase)
            && !e.StartsWith("index:dbo.SchemaMigrations.", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Existing application objects without migration history; use reconcile dry-run.");
        var earlier = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var effects = DeclaredEffects(file.Sql);
            if (!applied.ContainsKey(file.MigrationId))
            {
                var sql = Regex.Replace(file.Sql, @"--[^\r\n]*", "");
                // Repository SQL is trusted code. This conservative check rejects unsupported
                // transaction shapes; it is not a security parser for arbitrary supplied SQL.
                if (Regex.Matches(sql, @"\bBEGIN\s+TRAN(?:SACTION)?\b", RegexOptions.IgnoreCase).Count !=
                   Regex.Matches(sql, @"\bCOMMIT\b", RegexOptions.IgnoreCase).Count)
                    throw new InvalidOperationException($"Unbalanced transaction commands in '{file.MigrationId}'; runner owns the outer transaction.");
                var collisions = effects.Where(e => current.Contains(e) && !earlier.Contains(e)).Order().ToArray();
                if (collisions.Length > 0)
                    throw new InvalidOperationException($"Unrecorded schema effects for '{file.MigrationId}': {string.Join(", ", collisions)}. Refusing replay; use reconcile dry-run.");
            }
            earlier.UnionWith(effects);
        }
    }
}
