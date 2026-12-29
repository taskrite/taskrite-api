-- Creates the policy table and the trigger that refuses tokens in the wrong format. Nothing is refused yet.
-- See README.md for the order of the scripts and what each one needs.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
DECLARE @ExpectedDatabase sysname=N'<database name>';
DECLARE @TestedOnACopy bit=0, @ApiStopped bit=0;

IF DB_NAME()<>@ExpectedDatabase OR @TestedOnACopy<>1 OR @ApiStopped<>1
    THROW 50440, 'Set @ExpectedDatabase, @TestedOnACopy and @ApiStopped first.', 1;
IF @@TRANCOUNT<>0 OR (@@OPTIONS & 2)=2
    THROW 50440, 'Use a new session without an open transaction.', 1;
IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION'),0)<>1
    THROW 50440, 'Operator metadata visibility is required.', 1;
IF @@LOCK_TIMEOUT<>-1 THROW 50440, 'Use a clean session with default LOCK_TIMEOUT.', 1;
SET LOCK_TIMEOUT 5000;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult=sys.sp_getapplock @Resource=N'TaskRite.RefreshTokenStoragePolicy.v2',
        @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=5000;
    IF @LockResult<0 THROW 50440, 'Another session is running one of these scripts.', 1;
    IF NOT (EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U')
    AND c.name=N'Token' AND c.user_type_id=231 AND c.system_type_id=231
    AND c.max_length BETWEEN 192 AND 1700 AND c.is_nullable=0 AND c.is_computed=0)) OR NOT (EXISTS(SELECT 1 FROM sys.indexes i
    JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE i.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U') AND i.is_unique=1 AND i.is_disabled=0
      AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0 AND i.type IN (1,2)
      AND c.name=N'Token' AND ic.key_ordinal=1
      AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id
                     AND x.index_id=i.index_id AND x.key_ordinal>1)))
       OR COL_LENGTH('dbo.Users','AuthSecurityVersion') IS NULL
       OR COL_LENGTH('dbo.RefreshTokens','AuthSessionId') IS NULL
       OR COL_LENGTH('dbo.RefreshTokens','AuthSecurityVersion') IS NULL
        THROW 50440, 'Required existing auth schema/index missing; never replay history.', 1;
    DECLARE @NewTable bit=0;
    IF OBJECT_ID(N'dbo.RefreshTokenStoragePolicy',N'U') IS NULL
    BEGIN
        IF OBJECT_ID(N'dbo.RefreshTokenStoragePolicy') IS NOT NULL
            THROW 50440, 'Policy name occupied by another object.', 1;
        EXEC(N'CREATE TABLE dbo.RefreshTokenStoragePolicy(
    Id tinyint NOT NULL CONSTRAINT PK_RefreshTokenStoragePolicy PRIMARY KEY CLUSTERED,
    ContractVersion int NOT NULL,
    ActiveKeyId varchar(24) COLLATE Latin1_General_100_BIN2 NULL,
    LegacyReadUntilUtc datetime2(0) NULL,
    RequireHmacWrites bit NOT NULL,
    UpdatedAtUtc datetime2(0) NOT NULL CONSTRAINT DF_RTPolicy_Updated DEFAULT (sysutcdatetime()),
    CONSTRAINT CK_RTPolicy_Id CHECK ([Id]=(1)),
    CONSTRAINT CK_RTPolicy_Version CHECK ([ContractVersion]=(2)),
    CONSTRAINT CK_RTPolicy_Key CHECK ([ActiveKeyId] IS NULL OR datalength([ActiveKeyId])>=(1) AND datalength([ActiveKeyId])<=(24) AND datalength([ActiveKeyId])=len([ActiveKeyId]) AND NOT [ActiveKeyId] like ''%[^a-z0-9_-]%'' AND left([ActiveKeyId],(1)) like ''[a-z0-9]''),
    CONSTRAINT CK_RTPolicy_Required CHECK ([RequireHmacWrites]=(0) OR [ActiveKeyId] IS NOT NULL)
);');
        SET @NewTable=1;
    END;
    DECLARE @PolicySchemaReady bit=1;
IF CASE WHEN (OBJECT_ID(N'dbo.RefreshTokenStoragePolicy',N'U') IS NOT NULL) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN ((SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))=6) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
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
    ))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.key_constraints k JOIN sys.indexes i ON i.object_id=k.parent_object_id AND i.index_id=k.unique_index_id
      JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
      JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
      WHERE k.parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy') AND k.type=N'PK'
       AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0 AND c.name=N'Id' AND ic.key_ordinal=1
       AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>1))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN ((SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))=4) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Id' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([Id]=(1))'))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Version' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([ContractVersion]=(2))'))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Key' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([ActiveKeyId] IS NULL OR datalength([ActiveKeyId])>=(1) AND datalength([ActiveKeyId])<=(24) AND datalength([ActiveKeyId])=len([ActiveKeyId]) AND NOT [ActiveKeyId] like ''%[^a-z0-9_-]%'' AND left([ActiveKeyId],(1)) like ''[a-z0-9]'')'))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy')
      AND name=N'CK_RTPolicy_Required' AND is_disabled=0 AND is_not_trusted=0 AND is_not_for_replication=0
      AND CONVERT(varbinary(max),definition)=CONVERT(varbinary(max),N'([RequireHmacWrites]=(0) OR [ActiveKeyId] IS NOT NULL)'))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN ((SELECT COUNT(*) FROM sys.default_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))=1) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN (EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
      WHERE d.parent_object_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy') AND c.name=N'UpdatedAtUtc'
        AND d.name=N'DF_RTPolicy_Updated' AND CONVERT(varbinary(max),d.definition)=CONVERT(varbinary(max),N'(sysutcdatetime())'))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
IF CASE WHEN (NOT EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.RefreshTokenStoragePolicy'))) THEN 1 ELSE 0 END=0 SET @PolicySchemaReady=0;
    IF @PolicySchemaReady<>1 THROW 50440, 'Policy schema differs from canonical v2; no adoption or repair.', 1;
    IF @NewTable=1
        EXEC(N'INSERT dbo.RefreshTokenStoragePolicy(Id,ContractVersion,RequireHmacWrites) VALUES(1,2,0);');
    EXEC(N'IF (SELECT COUNT_BIG(*) FROM dbo.RefreshTokenStoragePolicy)<>1
        OR NOT EXISTS(SELECT 1 FROM dbo.RefreshTokenStoragePolicy WHERE Id=1 AND ContractVersion=2)
        THROW 50440, ''Existing policy row missing or invalid; no permissive recovery.'', 1;');
    IF OBJECT_ID(N'dbo.TR_RefreshTokens_RequireHmac') IS NULL
    BEGIN
        IF EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.RefreshTokens'))
            THROW 50440, 'Unexpected token triggers require review.', 1;
        EXEC(N'CREATE TRIGGER dbo.TR_RefreshTokens_RequireHmac ON dbo.RefreshTokens AFTER INSERT, UPDATE AS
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
END');
    END;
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
    IF @MetadataReady<>1 THROW 50440, 'Storage contract v2 metadata mismatch.', 1;
    EXEC(N'SELECT ContractVersion,ActiveKeyId,LegacyReadUntilUtc,RequireHmacWrites FROM dbo.RefreshTokenStoragePolicy WHERE Id=1;');
    COMMIT TRANSACTION;
    SET LOCK_TIMEOUT -1;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    SET LOCK_TIMEOUT -1;
    THROW;
END CATCH;
