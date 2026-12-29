-- Follow-up to 0067: CK_Principals_OnlyOneRef originally also tied the reference to Principal_Type
--   (USER -> User_ID only, AGENT -> Agent_ID only). 0067 kept only "exactly one reference" and dropped that rule.
-- Restored rule, now with Remote Studio agents:
--   USER  -> User_ID set, Agent_ID and RemoteAgent_ID NULL
--   AGENT -> exactly one of Agent_ID / RemoteAgent_ID set, User_ID NULL
-- Only a database whose constraint came from 0067 (mentions RemoteAgent_ID but not Principal_Type) is changed.
-- Idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Principals', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Principals', N'RemoteAgent_ID') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Principals_OnlyOneRef' AND parent_object_id = OBJECT_ID(N'dbo.Principals')
                 AND definition LIKE N'%RemoteAgent_ID%' AND definition NOT LIKE N'%Principal_Type%')
BEGIN
    BEGIN TRAN;
    ALTER TABLE dbo.Principals DROP CONSTRAINT CK_Principals_OnlyOneRef;
    EXEC(N'ALTER TABLE dbo.Principals WITH CHECK ADD CONSTRAINT CK_Principals_OnlyOneRef CHECK (
           (Principal_Type = ''USER'' AND User_ID IS NOT NULL AND Agent_ID IS NULL AND RemoteAgent_ID IS NULL)
        OR (Principal_Type = ''AGENT'' AND User_ID IS NULL
            AND ((Agent_ID IS NOT NULL AND RemoteAgent_ID IS NULL) OR (Agent_ID IS NULL AND RemoteAgent_ID IS NOT NULL))));');
    COMMIT TRAN;
END;
GO
