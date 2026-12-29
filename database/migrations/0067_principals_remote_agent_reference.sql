-- Additive fix for 0065: Principals.RemoteAgent_ID is a third kind of principal reference
-- (USER -> User_ID, legacy AGENT -> Agent_ID, Remote Studio AGENT -> RemoteAgent_ID).
-- Some databases carry CK_Principals_OnlyOneRef (created outside the migrations), which only knows User_ID/Agent_ID
-- and rejects a remote agent principal (both NULL). Creating a remote agent then fails with SQL error 547 (HTTP 503).
-- The constraint is redefined as "exactly one reference is set", counting RemoteAgent_ID too.
--  * Only a database that already has the constraint is changed; others are left as they are.
--  * The previous definition is printed before it is replaced.
-- Idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Principals', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Principals', N'RemoteAgent_ID') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Principals_OnlyOneRef' AND parent_object_id = OBJECT_ID(N'dbo.Principals')
                 AND definition NOT LIKE N'%RemoteAgent_ID%')
BEGIN
    DECLARE @previous nvarchar(max) = (SELECT definition FROM sys.check_constraints
        WHERE name = N'CK_Principals_OnlyOneRef' AND parent_object_id = OBJECT_ID(N'dbo.Principals'));
    PRINT N'CK_Principals_OnlyOneRef previous definition: ' + @previous;

    BEGIN TRAN;
    ALTER TABLE dbo.Principals DROP CONSTRAINT CK_Principals_OnlyOneRef;
    EXEC(N'ALTER TABLE dbo.Principals WITH CHECK ADD CONSTRAINT CK_Principals_OnlyOneRef CHECK (
          (CASE WHEN User_ID IS NULL THEN 0 ELSE 1 END)
        + (CASE WHEN Agent_ID IS NULL THEN 0 ELSE 1 END)
        + (CASE WHEN RemoteAgent_ID IS NULL THEN 0 ELSE 1 END) = 1);');
    COMMIT TRAN;
END;
GO
-- 0065's backfill could not insert principals while the old constraint was in place; add any that are missing.
IF OBJECT_ID(N'dbo.Principals', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.AgentStudioRemoteAgents', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Principals', N'RemoteAgent_ID') IS NOT NULL
    EXEC(N'INSERT dbo.Principals(Principal_Type,User_ID,Agent_ID,RemoteAgent_ID,Display_Name,Is_Active,Insert_Datetime)
        SELECT ''AGENT'',NULL,NULL,a.Id,a.Name,a.IsEnabled,SYSUTCDATETIME()
        FROM dbo.AgentStudioRemoteAgents a
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Principals p WHERE p.RemoteAgent_ID = a.Id);');
GO
