using System.Data.Common;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>
/// Durable sends rely on the exact keys and constraints of their two tables, so they are only offered when the
/// database has precisely that schema.
/// </summary>
public static class DurableChatCapability
{
    private const string Intents = "ChatMessageIntentsV1";
    private const string Links = "ChatMessageAttachmentLinksV1";

    private static readonly Dictionary<string, (string Type, int Length, int Scale)> ExpectedColumns = new()
    {
        [$"{Intents}.AccountId"] = ("int", 4, 0),
        [$"{Intents}.ProductId"] = ("int", 4, 0),
        [$"{Intents}.GroupId"] = ("int", 4, 0),
        [$"{Intents}.SenderId"] = ("int", 4, 0),
        [$"{Intents}.ClientMessageKey"] = ("varbinary", 128, 0),
        [$"{Intents}.FingerprintVersion"] = ("int", 4, 0),
        [$"{Intents}.PayloadHash"] = ("binary", 32, 0),
        [$"{Intents}.MessageId"] = ("int", 4, 0),
        [$"{Intents}.MentionUserIdsJson"] = ("nvarchar", -1, 0),
        [$"{Intents}.CreatedAt"] = ("datetime2", 8, 7),
        [$"{Links}.MessageId"] = ("int", 4, 0),
        [$"{Links}.FileId"] = ("int", 4, 0)
    };

    private static readonly Dictionary<string, string> ExpectedChecks = new()
    {
        ["CK_ChatMessageIntentsV1_Version"] = "FingerprintVersion=1",
        ["CK_ChatMessageIntentsV1_Mentions"] = "ISJSON(MentionUserIdsJson)=1",
        ["CK_ChatMessageIntentsV1_Key"] = "DATALENGTH(ClientMessageKey)>=1ANDDATALENGTH(ClientMessageKey)<=128"
    };

    private static readonly ForeignKeyTarget[] ExpectedForeignKeys =
    [
        new("FK_ChatMessageAttachmentLinksV1_Message", "MessageId", "ChatMessages", "Id", DeleteAction: 1),
        new("FK_ChatMessageAttachmentLinksV1_File", "FileId", "CDN_Files", "ID", DeleteAction: 0)
    ];

    // The migrations are the only source of the PostgreSQL schema, so its named constraints stand for the whole shape.
    private const string PostgreSqlConstraints = """
        SELECT COUNT(*) FROM pg_constraint
        WHERE convalidated AND (conrelid=to_regclass('dbo.chatmessageintentsv1') AND conname IN
            ('pk_chatmessageintentsv1','ux_chatmessageintentsv1_message','ck_chatmessageintentsv1_key','ck_chatmessageintentsv1_mentions','ck_chatmessageintentsv1_version')
          OR conrelid=to_regclass('dbo.chatmessageattachmentlinksv1') AND conname IN
            ('pk_chatmessageattachmentlinksv1','fk_chatmessageattachmentlinksv1_file','fk_chatmessageattachmentlinksv1_message'))
        """;
    private const int PostgreSqlConstraintCount = 8;

    public static async Task<bool> IsAvailableAsync(DbConnection connection, CancellationToken ct = default)
        => connection.Dialect().Provider == DatabaseProvider.PostgreSql
            ? await connection.ExecuteScalarAsync<int>(new CommandDefinition(PostgreSqlConstraints, commandTimeout: 5, cancellationToken: ct)) == PostgreSqlConstraintCount
            : await HasSqlServerSchemaAsync(connection, ct);

    private static async Task<bool> HasSqlServerSchemaAsync(DbConnection connection, CancellationToken ct)
        => await HasExpectedColumnsAsync(connection, ct)
            && await HasExpectedKeysAsync(connection, ct)
            && await HasExpectedChecksAsync(connection, ct)
            && await HasExpectedForeignKeysAsync(connection, ct);

    private static async Task<bool> HasExpectedColumnsAsync(DbConnection connection, CancellationToken ct)
    {
        var columns = await ReadAsync<Column>(connection,
            // SQL Server only: reads its catalog.
            @"
SELECT t.name AS TableName,c.name AS Name,TYPE_NAME(c.system_type_id) AS Type,CONVERT(int,c.max_length) AS Length,CONVERT(int,c.scale) AS Scale,
c.is_nullable AS Nullable,c.is_identity AS IdentityColumn,c.is_computed AS Computed,CONVERT(int,c.generated_always_type) AS Generated
FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
WHERE t.schema_id=SCHEMA_ID('dbo') AND t.name IN('ChatMessageIntentsV1','ChatMessageAttachmentLinksV1')
AND t.temporal_type=0 AND t.is_memory_optimized=0", ct);
        return columns.Length == ExpectedColumns.Count && columns.All(column =>
            ExpectedColumns.TryGetValue(column.TableName + "." + column.Name, out var expected)
            && expected == (column.Type, column.Length, column.Scale)
            && !column.Nullable && !column.IdentityColumn && !column.Computed && column.Generated == 0);
    }

    private static async Task<bool> HasExpectedKeysAsync(DbConnection connection, CancellationToken ct)
    {
        var indexes = await ReadAsync<IndexColumn>(connection,
            // SQL Server only: reads its catalog.
            @"
SELECT i.name AS Name,i.is_primary_key AS PrimaryKey,i.is_unique AS UniqueIndex,i.is_unique_constraint AS UniqueConstraint,
i.is_disabled AS Disabled,i.is_hypothetical AS Hypothetical,i.has_filter AS Filtered,i.ignore_dup_key AS IgnoreDuplicate,
c.name AS ColumnName,CONVERT(int,ic.key_ordinal) AS Ordinal,ic.is_descending_key AS DescendingKey,ic.is_included_column AS Included
FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
WHERE i.object_id IN(OBJECT_ID('dbo.ChatMessageIntentsV1'),OBJECT_ID('dbo.ChatMessageAttachmentLinksV1')) AND i.index_id>0", ct);
        return IsKey(indexes, "PK_ChatMessageIntentsV1", ["AccountId", "ProductId", "GroupId", "SenderId", "ClientMessageKey"], primaryKey: true)
            && IsKey(indexes, "UX_ChatMessageIntentsV1_Message", ["MessageId"], primaryKey: false)
            && IsKey(indexes, "PK_ChatMessageAttachmentLinksV1", ["MessageId", "FileId"], primaryKey: true);
    }

    private static bool IsKey(IndexColumn[] indexes, string name, string[] columns, bool primaryKey)
    {
        var parts = indexes.Where(index => index.Name == name).OrderBy(index => index.Ordinal).ToArray();
        return parts.Select(part => part.ColumnName).SequenceEqual(columns)
            && parts.All(part => part.PrimaryKey == primaryKey && part.UniqueIndex && (primaryKey || part.UniqueConstraint)
                && !part.Disabled && !part.Hypothetical && !part.Filtered && !part.IgnoreDuplicate && !part.DescendingKey && !part.Included);
    }

    private static async Task<bool> HasExpectedChecksAsync(DbConnection connection, CancellationToken ct)
    {
        var checks = await ReadAsync<Check>(connection,
            // SQL Server only: reads its catalog.
            @"
SELECT name AS Name,definition AS Definition,is_disabled AS Disabled,is_not_trusted AS Untrusted,is_not_for_replication AS ""Replication""
FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ChatMessageIntentsV1')", ct);
        return checks.Length == ExpectedChecks.Count && checks.All(check =>
            !check.Disabled && !check.Untrusted && !check.Replication
            && ExpectedChecks.TryGetValue(check.Name, out var definition)
            && Normalize(check.Definition) == Normalize(definition));
    }

    private static async Task<bool> HasExpectedForeignKeysAsync(DbConnection connection, CancellationToken ct)
    {
        var foreignKeys = await ReadAsync<ForeignKey>(connection,
            // SQL Server only: reads its catalog.
            @"
SELECT f.name AS Name,pc.name AS ParentColumn,OBJECT_SCHEMA_NAME(f.referenced_object_id) AS TargetSchema,
OBJECT_NAME(f.referenced_object_id) AS TargetTable,rc.name AS TargetColumn,
CONVERT(int,f.delete_referential_action) AS DeleteAction,CONVERT(int,f.update_referential_action) AS UpdateAction,
f.is_disabled AS Disabled,f.is_not_trusted AS Untrusted,f.is_not_for_replication AS ""Replication""
FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
JOIN sys.columns pc ON pc.object_id=k.parent_object_id AND pc.column_id=k.parent_column_id
JOIN sys.columns rc ON rc.object_id=k.referenced_object_id AND rc.column_id=k.referenced_column_id
WHERE f.parent_object_id=OBJECT_ID('dbo.ChatMessageAttachmentLinksV1')", ct);
        return foreignKeys.Length == ExpectedForeignKeys.Length && foreignKeys.All(key =>
            !key.Disabled && !key.Untrusted && !key.Replication && key.UpdateAction == 0 && key.TargetSchema == "dbo"
            && ExpectedForeignKeys.Contains(new(key.Name, key.ParentColumn, key.TargetTable, key.TargetColumn, key.DeleteAction)));
    }

    private static async Task<T[]> ReadAsync<T>(DbConnection connection, string sql, CancellationToken ct)
        => (await connection.QueryAsync<T>(new CommandDefinition(sql, commandTimeout: 5, cancellationToken: ct))).ToArray();

    // SQL Server stores its own bracketed, parenthesised form of a check definition.
    private static string Normalize(string definition) => Regex.Replace(definition, @"[\s\[\]()]", "").ToUpperInvariant();

    private sealed record ForeignKeyTarget(string Name, string ParentColumn, string TargetTable, string TargetColumn, int DeleteAction);
    private sealed record Column(string TableName, string Name, string Type, int Length, int Scale, bool Nullable, bool IdentityColumn, bool Computed, int Generated);
    private sealed record IndexColumn(string Name, bool PrimaryKey, bool UniqueIndex, bool UniqueConstraint, bool Disabled, bool Hypothetical, bool Filtered, bool IgnoreDuplicate, string ColumnName, int Ordinal, bool DescendingKey, bool Included);
    private sealed record Check(string Name, string Definition, bool Disabled, bool Untrusted, bool Replication);
    private sealed record ForeignKey(string Name, string ParentColumn, string TargetSchema, string TargetTable, string TargetColumn, int DeleteAction, int UpdateAction, bool Disabled, bool Untrusted, bool Replication);
}
