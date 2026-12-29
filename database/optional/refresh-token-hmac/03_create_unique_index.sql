-- Creates a unique index on Token when there is none. The old index stays.
-- See README.md for the order of the scripts and what each one needs.
IF @@TRANCOUNT<>0 OR (@@OPTIONS & 2)=2
BEGIN
    RAISERROR('Use a new session without an open transaction.',16,1);
    RETURN;
END;
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
DECLARE @ExpectedDatabase sysname=N'<database name>';
DECLARE @TestedOnACopy bit=0, @ApiStopped bit=0;

IF DB_NAME()<>@ExpectedDatabase OR @TestedOnACopy<>1 OR @ApiStopped<>1
    THROW 50440, 'Set @ExpectedDatabase, @TestedOnACopy and @ApiStopped first.', 1;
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
    AND c.max_length BETWEEN 192 AND 1700 AND c.is_nullable=0 AND c.is_computed=0)) THROW 50440, 'Token column incompatible.', 1;
    DECLARE @Rows bigint;
    SELECT @Rows=COUNT_BIG(*) FROM dbo.RefreshTokens WITH(TABLOCKX,HOLDLOCK);
    IF EXISTS(SELECT 1 FROM dbo.RefreshTokens GROUP BY Token HAVING COUNT_BIG(*)>1)
        THROW 50440, 'Duplicate Token values under current collation; no automatic deletion.', 1;
    IF NOT (EXISTS(SELECT 1 FROM sys.indexes i
    JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE i.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U') AND i.is_unique=1 AND i.is_disabled=0
      AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0 AND i.type IN (1,2)
      AND c.name=N'Token' AND ic.key_ordinal=1
      AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id
                     AND x.index_id=i.index_id AND x.key_ordinal>1)))
    BEGIN
        IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.RefreshTokens') AND name=N'UX_RefreshTokens_Token_HmacV2')
            THROW 50440, 'Named index exists with incompatible properties.', 1;
        CREATE UNIQUE NONCLUSTERED INDEX UX_RefreshTokens_Token_HmacV2 ON dbo.RefreshTokens(Token)
            WITH(IGNORE_DUP_KEY=OFF,ONLINE=OFF,MAXDOP=1);
    END;
    IF NOT (EXISTS(SELECT 1 FROM sys.indexes i
    JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE i.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U') AND i.is_unique=1 AND i.is_disabled=0
      AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0 AND i.type IN (1,2)
      AND c.name=N'Token' AND ic.key_ordinal=1
      AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id
                     AND x.index_id=i.index_id AND x.key_ordinal>1))) THROW 50440, 'Unique index verification failed.', 1;
    SELECT name,is_unique,is_disabled,ignore_dup_key FROM sys.indexes
        WHERE object_id=OBJECT_ID(N'dbo.RefreshTokens');
    COMMIT TRANSACTION;
    SET LOCK_TIMEOUT -1;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    SET LOCK_TIMEOUT -1;
    THROW;
END CATCH;
