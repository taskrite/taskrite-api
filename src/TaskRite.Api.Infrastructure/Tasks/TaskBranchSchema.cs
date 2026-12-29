using System.Data.Common;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Checks that the branch operation tables have exactly the columns, keys and constraints the workflow relies on.
/// Everything fails closed: a missing, disabled or changed object means the feature is unavailable.
/// </summary>
public static class TaskBranchSchema
{
    private const int CommandTimeoutSeconds = 5;

    // name:system_type_id:max_length:is_nullable, in column order.
    private static readonly string[] OperationColumns =
    [
        "OperationId:36:16:0",
        "TaskId:56:4:0",
        "ProductId:56:4:0",
        "ActorUserId:56:4:0",
        "ExpectedVersion:173:8:0",
        "RequestHash:173:32:0",
        "ConfigId:56:4:0",
        "MappingHash:173:32:0",
        "BranchName:231:400:0",
        "State:167:32:0",
        "RemoteSha:167:128:1",
        "RemoteCreated:104:1:1",
        "CompletedRevision:167:18:1",
        "CreatedAt:42:8:0",
        "UpdatedAt:42:8:0",
    ];

    // index:key ordinal:column:is_descending_key
    private static readonly string[] OperationKeys =
    [
        "PK_TaskBranchOperationsV1:1:OperationId:0",
        "UX_TaskBranchOperationsV1_Basis:1:TaskId:0",
        "UX_TaskBranchOperationsV1_Basis:2:ExpectedVersion:0",
    ];

    private static readonly string[] OperationStates =
    [
        "PENDING",
        "DISPATCHING",
        "REMOTESUCCEEDED",
        "COMPLETED",
        "CONFLICT",
        "DENIED",
        "UNKNOWN",
        "REJECTED",
    ];

    // table:name:system_type_id:max_length:is_nullable, by table and column order.
    private static readonly string[] RecoveryColumns =
    [
        "TaskBranchRecoveryAuditV1:Sequence:127:8:0",
        "TaskBranchRecoveryAuditV1:OperationId:36:16:0",
        "TaskBranchRecoveryAuditV1:ActorUserId:56:4:0",
        "TaskBranchRecoveryAuditV1:Event:167:32:0",
        "TaskBranchRecoveryAuditV1:Reason:167:64:0",
        "TaskBranchRecoveryAuditV1:LookupSha:167:128:1",
        "TaskBranchRecoveryAuditV1:EvidenceHash:175:64:1",
        "TaskBranchRecoveryAuditV1:CreatedAt:42:8:0",
        "TaskBranchRecoveryV1:OperationId:36:16:0",
        "TaskBranchRecoveryV1:LeaseId:36:16:1",
        "TaskBranchRecoveryV1:LeaseUntil:42:8:1",
        "TaskBranchRecoveryV1:Attempts:56:4:0",
        "TaskBranchRecoveryV1:NextAttemptAt:42:8:0",
        "TaskBranchRecoveryV1:Status:167:24:0",
        "TaskBranchRecoveryV1:Reason:167:64:1",
        "TaskBranchRecoveryV1:ApprovedSha:167:128:1",
        "TaskBranchRecoveryV1:EvidenceHash:175:64:1",
        "TaskBranchRecoveryV1:ApprovedBy:56:4:1",
        "TaskBranchRecoveryV1:UpdatedAt:42:8:0",
        "TaskBranchRecoveryV1:ReviewVersion:189:8:0",
    ];

    private static readonly string[] RecoveryStatusTerms =
    [
        "STATUS='AWAITING'",
        "STATUS='RUNNING'",
        "STATUS='NEEDSREVIEW'",
        "STATUS='COMPLETED'",
        "STATUS='CLOSEDRETAINED'",
    ];

    /// <summary>The table of branch operations, <c>TaskBranchOperationsV1</c>.</summary>
    public static async Task<bool> IsOperationTableReadyAsync(DbConnection connection)
    {
        // No migration creates these tables on PostgreSQL, so creating branches is unavailable there.
        if (connection.Dialect().Provider == DatabaseProvider.PostgreSql)
            return false;
        // SQL Server only: its catalog views.
        if (!await connection.ExecuteScalarAsync<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID('dbo.TaskBranchOperationsV1','U') IS NOT NULL
            AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID('dbo.TaskBranchOperationsV1'))=15
            AND EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.TaskBranchOperationsV1') AND name='PK_TaskBranchOperationsV1' AND is_primary_key=1 AND is_disabled=0 AND is_hypothetical=0 AND ignore_dup_key=0)
            AND EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.TaskBranchOperationsV1') AND name='UX_TaskBranchOperationsV1_Basis' AND is_unique_constraint=1 AND is_disabled=0 AND is_hypothetical=0 AND ignore_dup_key=0)
            AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.TaskBranchOperationsV1') AND name='CK_TaskBranchOperationsV1_State' AND is_disabled=0 AND is_not_trusted=0)
            AND EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID('dbo.TaskBranchOperationsV1') AND name='FK_TaskBranchOperationsV1_Task' AND referenced_object_id=OBJECT_ID('dbo.Tasks') AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)
            THEN 1 ELSE 0 END AS bit)
            """, commandTimeout: CommandTimeoutSeconds))
            return false;

        // SQL Server only: its catalog views.
        var columns = await connection.QueryAsync<string>("""
            SELECT CONCAT(name,':',system_type_id,':',max_length,':',is_nullable)
            FROM sys.columns
            WHERE object_id=OBJECT_ID('dbo.TaskBranchOperationsV1')
            ORDER BY column_id
            """, commandTimeout: CommandTimeoutSeconds);
        if (!columns.SequenceEqual(OperationColumns))
            return false;

        // SQL Server only: its catalog views.
        var specialColumns = await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.columns
            WHERE object_id=OBJECT_ID('dbo.TaskBranchOperationsV1')
            AND (is_identity=1 OR is_computed=1 OR generated_always_type<>0 OR (system_type_id=42 AND scale<>7))
            """, commandTimeout: CommandTimeoutSeconds);
        if (specialColumns != 0)
            return false;

        // SQL Server only: its catalog views.
        var keys = await connection.QueryAsync<string>("""
            SELECT CONCAT(i.name,':',k.key_ordinal,':',c.name,':',k.is_descending_key)
            FROM sys.indexes i
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE i.object_id=OBJECT_ID('dbo.TaskBranchOperationsV1')
            AND k.key_ordinal>0 AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0 AND i.ignore_dup_key=0 AND i.is_hypothetical=0
            ORDER BY i.name,k.key_ordinal
            """, commandTimeout: CommandTimeoutSeconds);
        if (!keys.SequenceEqual(OperationKeys))
            return false;

        // SQL Server only: its catalog views.
        var stateCheck = await connection.ExecuteScalarAsync<string>("""
            SELECT definition
            FROM sys.check_constraints
            WHERE parent_object_id=OBJECT_ID('dbo.TaskBranchOperationsV1') AND name='CK_TaskBranchOperationsV1_State' AND is_not_for_replication=0
            """, commandTimeout: CommandTimeoutSeconds);
        if (stateCheck is null || !AllowsExactlyTheKnownStates(stateCheck))
            return false;

        // SQL Server only: its catalog views.
        var taskForeignKeys = await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.foreign_keys f
            JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
            JOIN sys.columns p ON p.object_id=k.parent_object_id AND p.column_id=k.parent_column_id
            JOIN sys.columns r ON r.object_id=k.referenced_object_id AND r.column_id=k.referenced_column_id
            WHERE f.parent_object_id=OBJECT_ID('dbo.TaskBranchOperationsV1') AND f.name='FK_TaskBranchOperationsV1_Task'
            AND p.name='TaskId' AND r.name='Id' AND f.referenced_object_id=OBJECT_ID('dbo.Tasks') AND k.constraint_column_id=1
            AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0 AND f.delete_referential_action=0 AND f.update_referential_action=0
            """, commandTimeout: CommandTimeoutSeconds);
        return taskForeignKeys == 1;
    }

    /// <summary>The tables of the recovery runner, <c>TaskBranchRecoveryV1</c> and <c>TaskBranchRecoveryAuditV1</c>.</summary>
    public static async Task<bool> AreRecoveryTablesReadyAsync(DbConnection connection)
    {
        // No migration creates these tables on PostgreSQL, so creating branches is unavailable there.
        if (connection.Dialect().Provider == DatabaseProvider.PostgreSql)
            return false;
        // SQL Server only: its catalog views.
        var columns = await connection.QueryAsync<string>("""
            SELECT CONCAT(OBJECT_NAME(object_id),':',name,':',system_type_id,':',max_length,':',is_nullable)
            FROM sys.columns
            WHERE object_id IN(OBJECT_ID('dbo.TaskBranchRecoveryV1'),OBJECT_ID('dbo.TaskBranchRecoveryAuditV1'))
            ORDER BY OBJECT_NAME(object_id),column_id
            """, commandTimeout: CommandTimeoutSeconds);
        if (!columns.SequenceEqual(RecoveryColumns))
            return false;

        // SQL Server only: its catalog views.
        var specialColumns = await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.columns
            WHERE object_id IN(OBJECT_ID('dbo.TaskBranchRecoveryV1'),OBJECT_ID('dbo.TaskBranchRecoveryAuditV1'))
            AND (is_computed=1 OR rule_object_id<>0 OR generated_always_type<>0 OR is_identity<>CASE WHEN object_id=OBJECT_ID('dbo.TaskBranchRecoveryAuditV1') AND name='Sequence' THEN 1 ELSE 0 END)
            """, commandTimeout: CommandTimeoutSeconds);
        if (specialColumns != 0)
            return false;

        // SQL Server only: its catalog views.
        var trustedChecks = await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.check_constraints
            WHERE parent_object_id=OBJECT_ID('dbo.TaskBranchRecoveryV1') AND name IN('CK_TaskBranchRecoveryV1_Status','CK_TaskBranchRecoveryV1_Attempts')
            AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
            """, commandTimeout: CommandTimeoutSeconds);
        if (trustedChecks != 2)
            return false;

        // By name: the attempts check first, then the status check.
        // SQL Server only: its catalog views.
        var checks = (await connection.QueryAsync<string>("""
            SELECT definition
            FROM sys.check_constraints
            WHERE parent_object_id=OBJECT_ID('dbo.TaskBranchRecoveryV1')
            ORDER BY name
            """, commandTimeout: CommandTimeoutSeconds)).Select(NormalizeDefinition).ToArray();
        if (checks.Length != 2 || checks[0] != "ATTEMPTS>=0ANDATTEMPTS<=8")
            return false;
        if (!checks[1].Split("OR").Order().SequenceEqual(RecoveryStatusTerms.Order()))
            return false;

        // SQL Server only: its catalog views.
        var primaryKeys = await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.indexes i
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
            JOIN sys.columns col ON col.object_id=k.object_id AND col.column_id=k.column_id
            WHERE i.object_id IN(OBJECT_ID('dbo.TaskBranchRecoveryV1'),OBJECT_ID('dbo.TaskBranchRecoveryAuditV1'))
            AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0
            AND k.key_ordinal=1 AND NOT EXISTS(SELECT 1 FROM sys.index_columns extra WHERE extra.object_id=i.object_id AND extra.index_id=i.index_id AND extra.key_ordinal>1)
            AND ((i.object_id=OBJECT_ID('dbo.TaskBranchRecoveryV1') AND col.name='OperationId') OR(i.object_id=OBJECT_ID('dbo.TaskBranchRecoveryAuditV1') AND col.name='Sequence'))
            """, commandTimeout: CommandTimeoutSeconds);
        if (primaryKeys != 2)
            return false;

        // SQL Server only: its catalog views.
        var operationForeignKeys = await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM sys.foreign_keys f
            JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
            JOIN sys.columns p ON p.object_id=k.parent_object_id AND p.column_id=k.parent_column_id
            JOIN sys.columns r ON r.object_id=k.referenced_object_id AND r.column_id=k.referenced_column_id
            WHERE f.parent_object_id IN(OBJECT_ID('dbo.TaskBranchRecoveryV1'),OBJECT_ID('dbo.TaskBranchRecoveryAuditV1')) AND f.referenced_object_id=OBJECT_ID('dbo.TaskBranchOperationsV1')
            AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0 AND f.delete_referential_action=0 AND f.update_referential_action=0
            AND k.constraint_column_id=1 AND p.name='OperationId' AND r.name='OperationId'
            """, commandTimeout: CommandTimeoutSeconds);
        return operationForeignKeys == 2;
    }

    // SQL Server stores IN as a chain of ORs. Every term must be one known state; no other expression is accepted.
    internal static bool AllowsExactlyTheKnownStates(string checkDefinition)
    {
        var terms = NormalizeDefinition(checkDefinition).Split("OR");
        return terms.Length == OperationStates.Length
            && terms.Select(ReadStateTerm).Order().SequenceEqual(OperationStates.Order());
    }

    private static string ReadStateTerm(string term)
    {
        const string prefix = "STATE='";
        return term.StartsWith(prefix) && term.EndsWith("'") ? term[prefix.Length..^1] : "";
    }

    private static string NormalizeDefinition(string definition) => Regex.Replace(definition, @"[\s\[\]()]", "").ToUpperInvariant();
}
