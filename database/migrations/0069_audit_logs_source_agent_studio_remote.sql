-- Remote Studio writes its audit rows with [Source] = 'AgentStudioRemote' (RemoteStudioService event log).
-- Databases carrying CK_Audit_Logs_Source (created outside the migrations, e.g. "[Source]=N'Backend'") reject that value,
-- so creating a remote agent fails with SQL error 547 (HTTP 503 remote_studio_unavailable).
-- The existing rule is kept as it is and 'AgentStudioRemote' is added to it:
--  * Only a database whose constraint does not already allow 'AgentStudioRemote' is changed; others are left as they are.
--  * The previous definition is printed before it is replaced.
-- Idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Audit_Logs', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Audit_Logs_Source' AND parent_object_id = OBJECT_ID(N'dbo.Audit_Logs')
                 AND definition NOT LIKE N'%AgentStudioRemote%')
BEGIN
    DECLARE @previous nvarchar(max) = (SELECT definition FROM sys.check_constraints
        WHERE name = N'CK_Audit_Logs_Source' AND parent_object_id = OBJECT_ID(N'dbo.Audit_Logs'));
    PRINT N'CK_Audit_Logs_Source previous definition: ' + @previous;

    BEGIN TRAN;
    ALTER TABLE dbo.Audit_Logs DROP CONSTRAINT CK_Audit_Logs_Source;
    DECLARE @sql nvarchar(max) = N'ALTER TABLE dbo.Audit_Logs WITH CHECK ADD CONSTRAINT CK_Audit_Logs_Source CHECK ('
        + @previous + N' OR [Source] = N''AgentStudioRemote'');';
    EXEC(@sql);
    COMMIT TRAN;
END;
GO
