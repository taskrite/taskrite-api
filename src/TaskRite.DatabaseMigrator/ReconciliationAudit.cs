using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace TaskRite.DatabaseMigrator;

// Evidence report only. There is deliberately NO baseline/history write API.
internal static class ReconciliationAudit
{
    internal static async Task WriteAsync(SqlConnection connection, IReadOnlyList<MigrationFile> files,
        IReadOnlyDictionary<string, string> applied, TextWriter output, CancellationToken ct)
    {
        var current = await MigrationSafety.ReadEffectsAsync(connection, ct);
        var linkFindings = await CheckLinkContractAsync(connection, ct);
        var historyRows = new List<object>();
        await using (var history = connection.CreateCommand())
        {
            history.CommandText = "IF OBJECT_ID(N'dbo.SchemaMigrations',N'U') IS NOT NULL SELECT MigrationId,Checksum,AppliedAtUtc,DurationMs FROM dbo.SchemaMigrations ORDER BY MigrationId";
            await using var reader = await history.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                historyRows.Add(new { MigrationId = reader.GetString(0), Checksum = reader.GetString(1), AppliedAtUtc = reader.GetDateTime(2), DurationMs = reader.GetInt32(3) });
        }
        var results = files.Select(file =>
        {
            var declared = MigrationSafety.DeclaredEffects(file.Sql).Order().ToArray();
            applied.TryGetValue(file.MigrationId, out var recorded);
            var matches = recorded is not null && string.Equals(recorded, file.Checksum, StringComparison.OrdinalIgnoreCase);
            var link = file.MigrationId == "0031_support_ticket_task_links_contract";
            return new
            {
                file.MigrationId,
                SourceChecksum = file.Checksum,
                RecordedChecksum = recorded,
                History = recorded is null ? "MISSING" : matches ? "CHECKSUM_MATCHED" : "CHECKSUM_MISMATCH",
                DeclaredEffects = declared,
                ObservedNames = declared.Where(current.Contains).ToArray(),
                // Names alone never prove types, constraints, runtime semantics or historical DML.
                Schema = link ? (linkFindings.Count == 0 ? "METADATA_CONTRACT_MATCHED_DATA_NOT_VERIFIED" : "INCOMPATIBLE_OR_MISSING") : "NOT_VERIFIED",
                Findings = link ? linkFindings.ToArray() : new[] { "Complete versioned schema/data verifier is not available for this migration." },
                Data = "NOT_VERIFIED",
                EligibleForHistoryWrite = false,
                RequiredEvidence = "Versioned full-contract verifier; historical DML/default/trigger evidence where applicable; reviewed artifact and explicit approval."
            };
        }).ToArray();
        var artifact = string.Join("\n", files.Select(f => $"{f.MigrationId}:{f.Checksum}"));
        var report = new
        {
            FormatVersion = 1,
            AuditId = Guid.NewGuid(),
            CapturedAtUtc = DateTime.UtcNow,
            Server = connection.DataSource,
            Database = connection.Database,
            DryRun = true,
            WriteModeEnabled = false,
            ArtifactSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(artifact))).ToLowerInvariant(),
            UnknownHistoryIds = applied.Keys.Except(files.Select(f => f.MigrationId), StringComparer.OrdinalIgnoreCase).Order().ToArray(),
            ExistingHistory = applied.OrderBy(p => p.Key).Select(p => new { MigrationId = p.Key, Checksum = p.Value }).ToArray(),
            ExistingHistoryRows = historyRows,
            Verdict = "REVIEW_REQUIRED_NO_WRITES",
            Migrations = results,
            ApprovalPolicy = "No write path exists. A future separately reviewed mechanism must bind approval to target identity, exact artifact, complete evidence, expiry and expected history; preserve old records in an append-only audit ledger."
        };
        await output.WriteLineAsync(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static async Task<List<string>> CheckLinkContractAsync(SqlConnection c, CancellationToken ct)
    {
        var issues = new List<string>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
SELECT x.name,t.name,c.is_nullable,c.is_computed,c.is_identity,c.generated_always_type
FROM (VALUES('ProductId'),('TicketId'),('TaskId'),('CreatedAt'),('CreatedBy'),('IsDeleted')) x(name)
LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks',N'U') AND c.name=x.name
LEFT JOIN sys.types t ON t.user_type_id=c.user_type_id;
SELECT name FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks',N'U')
AND name NOT IN ('ProductId','TicketId','TaskId','CreatedAt','CreatedBy','IsDeleted')
AND is_nullable=0 AND is_identity=0 AND is_computed=0 AND default_object_id=0;
SELECT i.name,i.is_unique,i.is_disabled,i.has_filter,i.is_hypothetical,i.ignore_dup_key,
       c.name,ic.key_ordinal,ic.is_descending_key,ic.is_included_column
FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
WHERE i.object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks',N'U') ORDER BY i.name,ic.index_column_id;
SELECT f.name,f.is_disabled,f.is_not_trusted,f.delete_referential_action,f.update_referential_action,
       f.is_not_for_replication,pc.name,OBJECT_SCHEMA_NAME(f.referenced_object_id),OBJECT_NAME(f.referenced_object_id),rc.name
FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
JOIN sys.columns pc ON pc.object_id=k.parent_object_id AND pc.column_id=k.parent_column_id
JOIN sys.columns rc ON rc.object_id=k.referenced_object_id AND rc.column_id=k.referenced_column_id
WHERE f.parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks',N'U');
SELECT name FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks',N'U')
UNION ALL SELECT name FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks',N'U');
""";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var name = r.GetString(0);
            var kind = name == "CreatedAt" ? new[] { "datetime", "datetime2" } : new[] { name == "IsDeleted" ? "bit" : "int" };
            if (r.IsDBNull(1) || !kind.Contains(r.GetString(1)) || r.GetBoolean(2) || r.GetBoolean(3) || r.GetBoolean(4) || r.GetByte(5) != 0)
                issues.Add("Missing/incompatible runtime column: " + name);
        }
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            issues.Add("Additional mandatory insert column: " + r.GetString(0));
        await r.NextResultAsync(ct);
        var indexes = new Dictionary<string, IndexShape>();
        while (await r.ReadAsync(ct))
        {
            var name = r.GetString(0);
            if (!indexes.TryGetValue(name, out var index))
                indexes[name] = index = new(r.GetBoolean(1), r.GetBoolean(2), r.GetBoolean(3), r.GetBoolean(4), r.GetBoolean(5));
            if (r.GetBoolean(9))
                index.Includes.Add(r.GetString(6));
            else if (r.GetByte(7) > 0)
                index.Keys.Add((r.GetByte(7), r.GetString(6), r.GetBoolean(8)));
        }
        static bool Keys(IndexShape i, params (string, bool)[] expected) => i.Keys.OrderBy(k => k.Ordinal).Select(k => (k.Name, k.Desc)).SequenceEqual(expected);
        if (!indexes.Values.Any(i => i.Unique && !i.Disabled && !i.Filtered && !i.Hypothetical && !i.IgnoreDupKey && Keys(i, ("ProductId", false), ("TicketId", false), ("TaskId", false))))
            issues.Add("Canonical enabled unfiltered unique (ProductId,TicketId,TaskId) missing/incompatible.");
        if (!indexes.TryGetValue("IX_SupportTicketTaskLinks_Ticket", out var lookup) || lookup.Disabled || lookup.Filtered || lookup.Hypothetical ||
            !Keys(lookup, ("ProductId", false), ("TicketId", false), ("IsDeleted", false), ("CreatedAt", true)) || !lookup.Includes.Contains("TaskId"))
            issues.Add("Lookup index differs: expected (ProductId,TicketId,IsDeleted,CreatedAt DESC) INCLUDE(TaskId).");
        if (indexes.Values.Any(i => i.Unique && i.Keys.Count > 0 && i.Keys.All(k => k.Name is "ProductId" or "TicketId")))
            issues.Add("Additional unique key may block ticket-to-many-tasks.");
        await r.NextResultAsync(ct);
        var fks = new Dictionary<string, List<string>>();
        while (await r.ReadAsync(ct))
        {
            var name = r.GetString(0);
            if (!fks.TryGetValue(name, out var mappings))
                fks[name] = mappings = new();
            mappings.Add($"{r.GetString(6)}:{r.GetString(7)}.{r.GetString(8)}.{r.GetString(9)}");
            if (r.GetBoolean(1) || r.GetBoolean(2) || r.GetByte(3) != 0 || r.GetByte(4) != 0 || r.GetBoolean(5))
                issues.Add("FK disabled/untrusted/cascading/replication exception: " + name);
        }
        foreach (var (name, mapping) in new[] { ("Product", "ProductId:dbo.Products.ID"), ("Ticket", "TicketId:dbo.Support_Tickets.ID"), ("Task", "TaskId:dbo.Tasks.Id"), ("Creator", "CreatedBy:dbo.Users.ID") })
            if (!fks.TryGetValue("FK_SupportTicketTaskLinks_" + name, out var mappings) || mappings.Count != 1 || mappings[0] != mapping)
                issues.Add("Expected FK mapping missing/incompatible: " + name);
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            issues.Add("Additional CHECK/trigger requires manual semantic review: " + r.GetString(0));
        // Cross-product/orphan data is deliberately NOT scanned or certified here.
        return issues;
    }

    private sealed record IndexShape(bool Unique, bool Disabled, bool Filtered, bool Hypothetical, bool IgnoreDupKey)
    {
        public List<(byte Ordinal, string Name, bool Desc)> Keys { get; } = new();
        public HashSet<string> Includes { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
