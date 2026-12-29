-- Optional: drops the old index, which the unique index has made redundant.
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
DECLARE @ApproveOldIndexDrop bit=0,@IndexDependenciesReviewed bit=0;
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
    IF @ApproveOldIndexDrop<>1 OR @IndexDependenciesReviewed<>1
        THROW 50440, 'Separate index retirement approval/dependency review required.', 1;
    IF NOT (EXISTS(SELECT 1 FROM sys.indexes i
    JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE i.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U') AND i.is_unique=1 AND i.is_disabled=0
      AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0 AND i.type IN (1,2)
      AND c.name=N'Token' AND ic.key_ordinal=1
      AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id
                     AND x.index_id=i.index_id AND x.key_ordinal>1))) THROW 50440, 'Replacement unique index unavailable.', 1;
    IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.RefreshTokens') AND name=N'IX_RefreshTokens_Token')
    BEGIN
        IF NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
          JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
          WHERE i.object_id=OBJECT_ID(N'dbo.RefreshTokens') AND i.name=N'IX_RefreshTokens_Token'
           AND i.is_unique=0 AND i.type=2 AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
           AND i.is_primary_key=0 AND i.is_unique_constraint=0 AND ic.key_ordinal=1 AND c.name=N'Token'
           AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id
                           AND (x.key_ordinal>1 OR x.is_included_column=1)))
            THROW 50440, 'Old index is not the reviewed redundant single-column index.', 1;
        DROP INDEX IX_RefreshTokens_Token ON dbo.RefreshTokens;
    END;
    SELECT name,is_unique FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.RefreshTokens');
    COMMIT TRANSACTION;
    SET LOCK_TIMEOUT -1;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    SET LOCK_TIMEOUT -1;
    THROW;
END CATCH;
