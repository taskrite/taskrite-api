-- Optional: deletes the ended sessions of the old format.
-- See README.md for the order of the scripts and what each one needs.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
DECLARE @ExpectedDatabase sysname=N'<database name>';
DECLARE @TestedOnACopy bit=0, @ApiStopped bit=0;
DECLARE @ApproveDeleteRevokedSha bit=0,@ExpectedRevokedShaRows bigint=NULL;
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
    IF @ApproveDeleteRevokedSha<>1 OR @ExpectedRevokedShaRows IS NULL
        THROW 50440, 'Explicit cleanup approval and reviewed row count required.', 1;
    IF EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U'))
        THROW 50440, 'Inbound token foreign keys require a separate side-effect review.', 1;
    EXEC(N'IF NOT EXISTS(SELECT 1 FROM dbo.RefreshTokenStoragePolicy WHERE Id=1 AND ContractVersion=2
         AND RequireHmacWrites=1 AND LegacyReadUntilUtc IS NULL)
         THROW 50440,''Clean HMAC fence required.'',1;');
    DECLARE @Rows bigint;
    SELECT @Rows=COUNT_BIG(*) FROM dbo.RefreshTokens WITH(TABLOCKX,HOLDLOCK);
    IF EXISTS(SELECT 1 FROM dbo.RefreshTokens WHERE NOT (DATALENGTH(Token)=128 AND Token COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%') AND NOT (LEFT(Token,7) COLLATE Latin1_General_100_BIN2=N'rtf:v1:'
 AND CHARINDEX(N':',Token,8) BETWEEN 9 AND 32
 AND DATALENGTH(Token)=2*(CHARINDEX(N':',Token,8)+64)
 AND SUBSTRING(Token,8,CASE WHEN CHARINDEX(N':',Token,8) BETWEEN 9 AND 32 THEN CHARINDEX(N':',Token,8)-8 ELSE 0 END) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^a-z0-9_-]%'
 AND SUBSTRING(Token,8,1) COLLATE Latin1_General_100_BIN2 LIKE N'[a-z0-9]'
 AND RIGHT(Token,64) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%'))
        THROW 50440, 'Unknown token shapes require separate review.', 1;
    IF EXISTS(SELECT 1 FROM dbo.RefreshTokens WHERE DATALENGTH(Token)=128 AND Token COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%' AND IsRevoked=0)
        THROW 50440, 'Unrevoked legacy row; no cleanup.', 1;
    SELECT @Rows=COUNT_BIG(*) FROM dbo.RefreshTokens WHERE DATALENGTH(Token)=128 AND Token COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%' AND IsRevoked=1;
    IF @Rows<>@ExpectedRevokedShaRows THROW 50440, 'Cleanup snapshot changed.', 1;
    DELETE dbo.RefreshTokens WHERE DATALENGTH(Token)=128 AND Token COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%' AND IsRevoked=1;
    IF EXISTS(SELECT 1 FROM dbo.RefreshTokens WHERE DATALENGTH(Token)=128 AND Token COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%')
        THROW 50440, 'Legacy cleanup verification failed.', 1;
    SELECT @Rows DeletedRevokedShaRows;
    COMMIT TRANSACTION;
    SET LOCK_TIMEOUT -1;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    SET LOCK_TIMEOUT -1;
    THROW;
END CATCH;
