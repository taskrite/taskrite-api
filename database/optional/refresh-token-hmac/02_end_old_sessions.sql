-- Ends every session stored in the old SHA-256 format. These users have to sign in again.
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
DECLARE @ApproveRevoke bit=0, @ExpectedUnrevokedSha bigint=NULL;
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
    IF @ApproveRevoke<>1 OR @ExpectedUnrevokedSha IS NULL
        THROW 50440, 'Explicit revoke approval and reviewed count required.', 1;
    IF NOT (EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U')
    AND c.name=N'Token' AND c.user_type_id=231 AND c.system_type_id=231
    AND c.max_length BETWEEN 192 AND 1700 AND c.is_nullable=0 AND c.is_computed=0)) OR COL_LENGTH('dbo.RefreshTokens','AuthSessionId') IS NULL
        THROW 50440, 'Required session schema missing.', 1;
    IF EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.RefreshTokens',N'U'))
       AND NOT (EXISTS(SELECT 1 FROM sys.triggers tr JOIN sys.sql_modules m ON m.object_id=tr.object_id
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
END',CHAR(13)+CHAR(10),CHAR(10)))))
    AND NOT EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.RefreshTokens',N'U')
                    AND object_id<>OBJECT_ID(N'dbo.TR_RefreshTokens_RequireHmac',N'TR')))
        THROW 50440, 'Unexpected refresh-token trigger or definition; review without disabling.', 1;
    IF EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.RefreshTokens',N'U'))
        THROW 50440, 'Inbound token foreign keys require a separate side-effect review.', 1;
    DECLARE @Rows bigint;
    SELECT @Rows=COUNT_BIG(*) FROM dbo.RefreshTokens WITH(TABLOCKX,HOLDLOCK);
    IF EXISTS(SELECT 1 FROM dbo.RefreshTokens WHERE NOT (DATALENGTH(Token)=128 AND Token COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%'))
        THROW 50440, 'dbo.RefreshTokens holds rows in an unknown format; run 01_count_sessions.sql.', 1;
    SELECT @Rows=COUNT_BIG(*) FROM dbo.RefreshTokens WHERE IsRevoked=0;
    IF @Rows<>@ExpectedUnrevokedSha THROW 50440, 'Snapshot changed; repeat preflight, do not bypass count.', 1;
    UPDATE dbo.RefreshTokens SET IsRevoked=1,RevokedAt=GETDATE() WHERE IsRevoked=0;
    IF EXISTS(SELECT 1 FROM dbo.RefreshTokens WHERE IsRevoked=0)
        THROW 50440, 'Revocation verification failed.', 1;
    SELECT @Rows RevokedRows,COUNT_BIG(*) RemainingUnrevoked FROM dbo.RefreshTokens WHERE IsRevoked=0;
    COMMIT TRANSACTION;
    SET LOCK_TIMEOUT -1;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    SET LOCK_TIMEOUT -1;
    THROW;
END CATCH;
