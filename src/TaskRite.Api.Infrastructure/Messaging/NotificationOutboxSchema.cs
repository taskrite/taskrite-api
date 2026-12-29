using System.Data.Common;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>
/// Checks that the outbox table is exactly the one its migration creates. The outbox refuses to work on any other
/// shape, because a missing key or constraint would silently weaken the delivery guarantee.
/// </summary>
public static class NotificationOutboxSchema
{
    // SQL Server only: reads its catalog.
    private const string HasExpectedTable = @"
            SELECT CAST(CASE WHEN
                EXISTS(SELECT 1 FROM sys.tables
                    WHERE object_id=OBJECT_ID(N'dbo.NotificationOutboxV1') AND temporal_type=0 AND is_memory_optimized=0)
                AND (SELECT COUNT(*) FROM sys.columns
                    WHERE object_id=OBJECT_ID(N'dbo.NotificationOutboxV1'))=20
                AND NOT EXISTS(SELECT 1 FROM (VALUES
                        (N'EventId',36,16,0),(N'DedupKey',173,32,0),(N'EventType',231,80,0),(N'SchemaVersion',56,4,0),
                        (N'AccountId',56,4,0),(N'ProductId',56,4,0),(N'AggregateId',56,4,0),(N'OperationId',231,256,0),
                        (N'Payload',231,-1,0),(N'PayloadHash',173,32,0),(N'CreatedAt',42,8,0),(N'AvailableAt',42,8,0),
                        (N'State',48,1,0),(N'AttemptCount',56,4,0),(N'LeaseOwner',36,16,1),(N'LeaseUntil',42,8,1),
                        (N'LeaseGeneration',127,8,0),(N'LastErrorCode',167,64,1),(N'CompletedAt',42,8,1),(N'CorrelationId',36,16,0)
                        ) e(n,t,l,nullable)
                    WHERE NOT EXISTS(SELECT 1 FROM sys.columns x
                        WHERE x.object_id=OBJECT_ID(N'dbo.NotificationOutboxV1') AND x.name=e.n AND x.system_type_id=e.t AND x.user_type_id=x.system_type_id
                        AND x.max_length=e.l AND x.is_nullable=e.nullable
                        AND x.is_identity=0 AND x.is_computed=0 AND x.generated_always_type=0
                        AND x.default_object_id=0 AND x.rule_object_id=0
                        AND (x.system_type_id<>42 OR x.scale=7)))
                AND NOT EXISTS(SELECT 1 FROM sys.triggers
                    WHERE parent_id=OBJECT_ID(N'dbo.NotificationOutboxV1'))
                AND NOT EXISTS(SELECT 1 FROM sys.security_predicates
                    WHERE target_object_id=OBJECT_ID(N'dbo.NotificationOutboxV1'))
                AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys
                    WHERE parent_object_id=OBJECT_ID(N'dbo.NotificationOutboxV1'))
                AND (SELECT COUNT(*) FROM sys.indexes
                    WHERE object_id=OBJECT_ID(N'dbo.NotificationOutboxV1') AND index_id>0)=3
                AND EXISTS(SELECT 1 FROM sys.indexes i
                    WHERE i.object_id=OBJECT_ID(N'dbo.NotificationOutboxV1') AND i.name=N'PK_NotificationOutboxV1'
                    AND i.is_primary_key=1 AND i.is_unique=1 AND i.type=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.ignore_dup_key=0
                    AND i.has_filter=0
                    AND (SELECT COUNT(*) FROM sys.index_columns k
                        WHERE k.object_id=i.object_id AND k.index_id=i.index_id)=1
                    AND EXISTS(SELECT 1 FROM sys.index_columns k
                        JOIN sys.columns x ON x.object_id=k.object_id AND x.column_id=k.column_id
                        WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND x.name=N'EventId'))
                AND EXISTS(SELECT 1 FROM sys.indexes i
                    WHERE i.object_id=OBJECT_ID(N'dbo.NotificationOutboxV1') AND i.name=N'UX_NotificationOutboxV1_Dedup'
                    AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.ignore_dup_key=0
                    AND i.has_filter=0
                    AND (SELECT COUNT(*) FROM sys.index_columns k
                        WHERE k.object_id=i.object_id AND k.index_id=i.index_id)=1
                    AND EXISTS(SELECT 1 FROM sys.index_columns k
                        JOIN sys.columns x ON x.object_id=k.object_id AND x.column_id=k.column_id
                        WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND x.name=N'DedupKey'))
                AND EXISTS(SELECT 1 FROM sys.indexes i
                    WHERE i.object_id=OBJECT_ID(N'dbo.NotificationOutboxV1') AND i.name=N'IX_NotificationOutboxV1_Due'
                    AND i.is_unique=0 AND i.is_disabled=0 AND i.is_hypothetical=0
                    AND i.has_filter=0
                    AND (SELECT COUNT(*) FROM sys.index_columns k
                        WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0)=3
                    AND NOT EXISTS(SELECT 1 FROM (VALUES(1,N'State'),(2,N'AvailableAt'),(3,N'CreatedAt')) e(o,n)
                        WHERE NOT EXISTS(SELECT 1 FROM sys.index_columns k
                            JOIN sys.columns x ON x.object_id=k.object_id AND x.column_id=k.column_id
                            WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=e.o AND x.name=e.n)))
            THEN 1 ELSE 0 END AS bit)";

    // SQL Server only: reads its catalog.
    private const string ReadCheckConstraints = @"
            SELECT name,definition,is_disabled AS Disabled,is_not_trusted AS Untrusted,is_not_for_replication AS Replicated
            FROM sys.check_constraints
            WHERE parent_object_id=OBJECT_ID(N'dbo.NotificationOutboxV1')";

    // The migrations are the only source of the PostgreSQL schema, so columns, keys and constraints are found by name.
    private const string HasExpectedPostgreSqlTable = """
        SELECT CAST(CASE WHEN
            (SELECT COUNT(*) FROM pg_attribute
                WHERE attrelid=to_regclass('dbo.notificationoutboxv1') AND attnum>0 AND NOT attisdropped)=20
            AND (SELECT COUNT(*) FROM pg_constraint
                WHERE conrelid=to_regclass('dbo.notificationoutboxv1') AND convalidated AND conname IN
                ('pk_notificationoutboxv1','ck_notificationoutboxv1_state','ck_notificationoutboxv1_attempts','ck_notificationoutboxv1_scope'))=4
            AND EXISTS(SELECT 1 FROM pg_index
                WHERE indexrelid=to_regclass('dbo.ux_notificationoutboxv1_dedup') AND indisunique AND indisvalid AND indpred IS NULL)
            AND EXISTS(SELECT 1 FROM pg_index
                WHERE indexrelid=to_regclass('dbo.ix_notificationoutboxv1_due') AND indisvalid AND indpred IS NULL)
            AND NOT EXISTS(SELECT 1 FROM pg_trigger
                WHERE tgrelid=to_regclass('dbo.notificationoutboxv1') AND NOT tgisinternal)
        THEN 1 ELSE 0 END AS bit)
        """;

    // Definitions as SQL Server stores them, without brackets, parentheses and spaces.
    private static readonly Dictionary<string, string> ExpectedChecks = new()
    {
        ["CK_NotificationOutboxV1_State"] = "STATE>=0ANDSTATE<=3",
        ["CK_NotificationOutboxV1_Attempts"] = "ATTEMPTCOUNT>=0ANDLEASEGENERATION>=0",
        ["CK_NotificationOutboxV1_Scope"] = "ACCOUNTID>0ANDPRODUCTID>0ANDAGGREGATEID>0ANDSCHEMAVERSION=1"
    };

    public static async Task RequireAsync(DbConnection connection, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var postgreSql = connection.Dialect().Provider == DatabaseProvider.PostgreSql;
        if (!await connection.ExecuteScalarAsync<bool>(NotificationOutboxSql.Command(
            postgreSql ? HasExpectedPostgreSqlTable : HasExpectedTable, null, transaction, cancellationToken)))
            throw new NotificationOutboxUnavailableException();
        if (postgreSql)
            return;

        var checks = (await connection.QueryAsync<CheckRow>(NotificationOutboxSql.Command(ReadCheckConstraints, null, transaction, cancellationToken))).ToArray();
        if (checks.Length != ExpectedChecks.Count || !checks.All(IsExpected))
            throw new NotificationOutboxUnavailableException();
    }

    private static bool IsExpected(CheckRow check)
        => check is { Disabled: false, Untrusted: false, Replicated: false }
            && ExpectedChecks.TryGetValue(check.Name, out var definition)
            && Regex.Replace(check.Definition, @"[\s\[\]()]", "").ToUpperInvariant() == definition;

    private sealed record CheckRow(string Name, string Definition, bool Disabled, bool Untrusted, bool Replicated);
}
