namespace TaskRite.Api.Infrastructure.Auth;

// Storage contract v2 is independent of the rtf:v1 HMAC envelope.
// SQL candidates and runtime must share these exact definitions. No secrets are held here.
internal static class RefreshTokenStorageContract
{
    internal const int Version = 2;
    // SQL Server only: the trigger that refuses unprotected tokens.
    internal const string TriggerDefinition = """
CREATE TRIGGER dbo.TR_RefreshTokens_RequireHmac ON dbo.RefreshTokens AFTER INSERT, UPDATE AS
BEGIN
    -- TaskRite.RefreshTokenStorageContract.v2; exact definition is pinned by the API.
    SET NOCOUNT ON;
    IF NOT UPDATE(Token) RETURN;
    DECLARE @required bit, @key varchar(24);
    SELECT @required=RequireHmacWrites, @key=ActiveKeyId
    FROM dbo.RefreshTokenStoragePolicy WHERE Id=1 AND ContractVersion=2;
    IF @required IS NULL THROW 50441, 'Refresh token policy unavailable.', 1;
    IF @required=0 RETURN;
    DECLARE @prefix nvarchar(40)=N'rtf:v1:'+@key+N':';
    IF @key IS NULL OR EXISTS(SELECT 1 FROM inserted WHERE
        LEFT(Token,LEN(@prefix)) COLLATE Latin1_General_100_BIN2<>@prefix COLLATE Latin1_General_100_BIN2
        OR DATALENGTH(Token)<>2*(LEN(@prefix)+64)
        OR SUBSTRING(Token,LEN(@prefix)+1,64) COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9a-f]%')
        THROW 50441, 'Refresh token write requires active fingerprint format.', 1;
END
""";
    // Every condition must hold. Each gets its own small plan, all in one command; NULL counts as failure.
    // SQL Server only: reads the system catalog and compares it with the exact text SQL Server stores.
    internal const string MetadataBatch = """
DECLARE @MetadataReady bit=1;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U')
    AND c.name=N'Token' AND c.user_type_id=231 AND c.system_type_id=231
    AND c.max_length BETWEEN 192 AND 1700 AND c.is_nullable=0 AND c.is_computed=0)) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.indexes i
    JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE i.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U') AND i.is_unique=1 AND i.is_disabled=0
      AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0 AND i.type IN (1,2)
      AND c.name=N'Token' AND ic.key_ordinal=1
      AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id
                     AND x.index_id=i.index_id AND x.key_ordinal>1))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (OBJECT_ID(N'dbo.RefreshTokenStoragePolicy',N'U') IS NOT NULL) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN ((SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))=6) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy') AND NOT (
      (c.name=N'Id' AND c.system_type_id=48 AND c.user_type_id=48 AND c.max_length=1
       AND c.is_nullable=0 AND c.is_computed=0 AND c.is_identity=0 AND c.scale=0) OR
      (c.name=N'ContractVersion' AND c.system_type_id=56 AND c.user_type_id=56 AND c.max_length=4
       AND c.is_nullable=0 AND c.is_computed=0 AND c.is_identity=0 AND c.scale=0) OR
      (c.name=N'ActiveKeyId' AND c.system_type_id=167 AND c.user_type_id=167 AND c.max_length=24
       AND c.is_nullable=1 AND c.is_computed=0 AND c.is_identity=0 AND c.scale=0 AND c.collation_name=N'Latin1_General_100_BIN2') OR
      (c.name=N'LegacyReadUntilUtc' AND c.system_type_id=42 AND c.user_type_id=42 AND c.max_length=6
       AND c.is_nullable=1 AND c.is_computed=0 AND c.is_identity=0 AND c.scale=0) OR
      (c.name=N'RequireHmacWrites' AND c.system_type_id=104 AND c.user_type_id=104 AND c.max_length=1
       AND c.is_nullable=0 AND c.is_computed=0 AND c.is_identity=0 AND c.scale=0) OR
      (c.name=N'UpdatedAtUtc' AND c.system_type_id=42 AND c.user_type_id=42 AND c.max_length=6
       AND c.is_nullable=0 AND c.is_computed=0 AND c.is_identity=0 AND c.scale=0)
    ))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.key_constraints k JOIN sys.indexes i ON i.object_id=k.parent_object_id AND i.index_id=k.unique_index_id
      JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
      JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
      WHERE k.parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy') AND k.type=N'PK'
       AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0 AND c.name=N'Id' AND ic.key_ordinal=1
       AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>1))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN ((SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))=4) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Id' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([Id]=(1))'))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Version' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([ContractVersion]=(2))'))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Key' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([ActiveKeyId] IS NULL OR datalength([ActiveKeyId])>=(1) AND datalength([ActiveKeyId])<=(24) AND datalength([ActiveKeyId])=len([ActiveKeyId]) AND NOT [ActiveKeyId] like ''%[^a-z0-9_-]%'' AND left([ActiveKeyId],(1)) like ''[a-z0-9]'')'))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Required' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([RequireHmacWrites]=(0) OR [ActiveKeyId] IS NOT NULL)'))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN ((SELECT COUNT(*) FROM sys.default_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))=1) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
      WHERE d.parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy') AND c.name=N'UpdatedAtUtc'
        AND d.name=N'DF_RTPolicy_Updated' AND CONVERT(varbinary(max),d.definition)=CONVERT(varbinary(max),N'(sysutcdatetime())'))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (NOT EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.triggers tr JOIN sys.sql_modules m ON m.object_id=tr.object_id
    WHERE tr.object_id=OBJECT_ID(N'dbo.TR_RefreshTokens_RequireHmac',N'TR')
      AND tr.parent_id=OBJECT_ID(N'dbo.RefreshTokens',N'U') AND tr.type=N'TR'
      AND tr.is_disabled=0 AND tr.is_instead_of_trigger=0 AND tr.is_not_for_replication=0
      AND m.uses_ansi_nulls=1 AND m.uses_quoted_identifier=1
      AND HASHBYTES('SHA2_256',CONVERT(varbinary(max),REPLACE(m.definition,CHAR(13)+CHAR(10),CHAR(10))))
          =HASHBYTES('SHA2_256',CONVERT(varbinary(max),REPLACE(N'CREATE TRIGGER dbo.TR_RefreshTokens_RequireHmac ON dbo.RefreshTokens AFTER INSERT, UPDATE AS
BEGIN
    -- TaskRite.RefreshTokenStorageContract.v2; exact definition is pinned by the API.
    SET NOCOUNT ON;
    IF NOT UPDATE(Token) RETURN;
    DECLARE @required bit, @key varchar(24);
    SELECT @required=RequireHmacWrites, @key=ActiveKeyId
    FROM dbo.RefreshTokenStoragePolicy WHERE Id=1 AND ContractVersion=2;
    IF @required IS NULL THROW 50441, ''Refresh token policy unavailable.'', 1;
    IF @required=0 RETURN;
    DECLARE @prefix nvarchar(40)=N''rtf:v1:''+@key+N'':'';
    IF @key IS NULL OR EXISTS(SELECT 1 FROM inserted WHERE
        LEFT(Token,LEN(@prefix)) COLLATE Latin1_General_100_BIN2<>@prefix COLLATE Latin1_General_100_BIN2
        OR DATALENGTH(Token)<>2*(LEN(@prefix)+64)
        OR SUBSTRING(Token,LEN(@prefix)+1,64) COLLATE Latin1_General_100_BIN2 LIKE N''%[^0-9a-f]%'')
        THROW 50441, ''Refresh token write requires active fingerprint format.'', 1;
END',CHAR(13)+CHAR(10),CHAR(10)))))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
IF CASE WHEN (NOT EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.RefreshTokens',N'U')
                    AND object_id<>OBJECT_ID(N'dbo.TR_RefreshTokens_RequireHmac',N'TR'))) THEN 1 ELSE 0 END=0 SET @MetadataReady=0;
""";
}
