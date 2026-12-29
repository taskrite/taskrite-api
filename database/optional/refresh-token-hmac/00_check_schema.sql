-- Shows the columns, indexes, triggers and foreign keys of dbo.RefreshTokens. Reads metadata only.
-- See README.md for the order of the scripts and what each one needs.
SELECT
    DB_NAME() AS DatabaseName,
    CONVERT(nvarchar(128), SERVERPROPERTY('ProductVersion')) AS SqlVersion,
    (SELECT compatibility_level FROM sys.databases
     WHERE database_id = DB_ID()) AS CompatibilityLevel,
    HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION') AS CanViewDefinition,
    @@TRANCOUNT AS OpenTransactions,
    CASE WHEN (@@OPTIONS & 2) = 2 THEN 1 ELSE 0 END AS ImplicitTransactionsOn,
    CASE WHEN SCHEMA_ID(N'dbo') IS NOT NULL THEN 1 ELSE 0 END AS DboSchemaVisible,
    CASE WHEN OBJECT_ID(N'dbo.RefreshTokens', N'U') IS NOT NULL
         THEN 1 ELSE 0 END AS RefreshTokensVisible,
    CASE WHEN OBJECT_ID(N'dbo.RefreshTokenStoragePolicy', N'U') IS NOT NULL
         THEN 1 ELSE 0 END AS PolicyTableVisible;

SELECT
    TYPE_NAME(c.user_type_id) AS TokenType,
    c.max_length AS TokenMaxBytes,
    CASE WHEN c.system_type_id IN (231, 239) AND c.max_length <> -1
         THEN c.max_length / 2 END AS TokenMaxUtf16Units,
    c.is_nullable AS IsNullable,
    c.is_computed AS IsComputed,
    c.collation_name AS CollationName
FROM sys.columns AS c
WHERE c.object_id = OBJECT_ID(N'dbo.RefreshTokens', N'U')
  AND c.name = N'Token';

SELECT
    i.name AS IndexName, i.type_desc AS IndexType,
    i.is_unique AS IsUnique, i.is_disabled AS IsDisabled,
    i.is_hypothetical AS IsHypothetical, i.has_filter AS HasFilter,
    SUM(CASE WHEN ic.key_ordinal > 0 THEN 1 ELSE 0 END) AS KeyColumnCount,
    MAX(CASE WHEN c.name = N'Token' AND ic.key_ordinal = 1
             THEN 1 ELSE 0 END) AS TokenFirstKey
FROM sys.indexes AS i
LEFT JOIN sys.index_columns AS ic
  ON ic.object_id = i.object_id AND ic.index_id = i.index_id
LEFT JOIN sys.columns AS c
  ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.object_id = OBJECT_ID(N'dbo.RefreshTokens', N'U')
  AND i.index_id > 0
GROUP BY i.name, i.type_desc, i.is_unique, i.is_disabled,
         i.is_hypothetical, i.has_filter
ORDER BY i.name;

SELECT
    tr.name AS TriggerName,
    OBJECT_SCHEMA_NAME(tr.parent_id) AS ParentSchema,
    OBJECT_NAME(tr.parent_id) AS ParentTable,
    tr.is_disabled AS IsDisabled,
    tr.is_instead_of_trigger AS IsInsteadOf,
    tr.is_not_for_replication AS IsNotForReplication,
    CASE WHEN tr.name = N'TR_RefreshTokens_RequireHmac'
          AND tr.parent_id = OBJECT_ID(N'dbo.RefreshTokens', N'U')
         THEN 1 ELSE 0 END AS ExpectedFence
FROM sys.triggers AS tr
WHERE tr.parent_id = OBJECT_ID(N'dbo.RefreshTokens', N'U')
   OR tr.object_id = OBJECT_ID(N'dbo.TR_RefreshTokens_RequireHmac', N'TR')
ORDER BY tr.name;
SELECT c.name ColumnName,TYPE_NAME(c.user_type_id) TypeName,c.max_length,c.is_nullable
FROM sys.columns c
WHERE (c.object_id=OBJECT_ID(N'dbo.RefreshTokens') AND c.name IN
    (N'UserId',N'AuthSessionId',N'AuthSecurityVersion',N'IsRevoked',N'RevokedAt',N'ExpiresAt'))
 OR (c.object_id=OBJECT_ID(N'dbo.Users') AND c.name=N'AuthSecurityVersion');
SELECT name, is_disabled, delete_referential_action_desc,update_referential_action_desc
FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.RefreshTokens');
SELECT COUNT_BIG(*) ExplicitTokenPermissionEntries
FROM sys.database_permissions WHERE class=1 AND major_id=OBJECT_ID(N'dbo.RefreshTokens');
-- Counts/metadata only; permission entries are not a complete effective-permission audit.
