-- Additive: lets tasks be assigned to Remote Studio agents and lets the server finish a runner job
-- (branch pushed by the runner -> server opens the GitLab MR -> task moves to review).
--  * Principals.RemoteAgent_ID: a Remote Studio agent becomes an assignable AGENT principal (Agent_ID stays NULL).
--  * AgentStudioRemoteAgents defaults: GitLab config + base branch used when a task is auto-queued on assignment.
--  * AgentStudioRemoteJobs result columns: branch/head reported by the runner and server-side finalization state.
--  * AgentStudioRemoteJobMessages: short progress/failure messages reported by the runner.
--  * Agent_Secrets.ProviderApiKey_Encrypted: provider (LLM) keys are no longer kept server-side; existing values are cleared.
-- Idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Principals', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Principals', N'RemoteAgent_ID') IS NULL
    ALTER TABLE dbo.Principals ADD RemoteAgent_ID uniqueidentifier NULL;
GO
IF OBJECT_ID(N'dbo.Principals', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Principals_RemoteAgent' AND object_id = OBJECT_ID(N'dbo.Principals'))
    CREATE UNIQUE INDEX UX_Principals_RemoteAgent ON dbo.Principals(RemoteAgent_ID) WHERE RemoteAgent_ID IS NOT NULL;
GO
-- Backfill: every existing remote agent gets its assignable principal.
IF OBJECT_ID(N'dbo.Principals', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.AgentStudioRemoteAgents', N'U') IS NOT NULL
    EXEC(N'INSERT dbo.Principals(Principal_Type,User_ID,Agent_ID,RemoteAgent_ID,Display_Name,Is_Active,Insert_Datetime)
        SELECT ''AGENT'',NULL,NULL,a.Id,a.Name,a.IsEnabled,SYSUTCDATETIME()
        FROM dbo.AgentStudioRemoteAgents a
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Principals p WHERE p.RemoteAgent_ID = a.Id);');
GO
IF OBJECT_ID(N'dbo.AgentStudioRemoteAgents', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AgentStudioRemoteAgents', N'DefaultGitLabConfigId') IS NULL
    ALTER TABLE dbo.AgentStudioRemoteAgents ADD DefaultGitLabConfigId int NULL;
IF OBJECT_ID(N'dbo.AgentStudioRemoteAgents', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AgentStudioRemoteAgents', N'DefaultBaseBranch') IS NULL
    ALTER TABLE dbo.AgentStudioRemoteAgents ADD DefaultBaseBranch nvarchar(200) NULL;
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AgentStudioRemoteJobs', N'ResultBranch') IS NULL
    ALTER TABLE dbo.AgentStudioRemoteJobs ADD ResultBranch nvarchar(200) NULL;
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AgentStudioRemoteJobs', N'ResultHeadSha') IS NULL
    ALTER TABLE dbo.AgentStudioRemoteJobs ADD ResultHeadSha char(40) NULL;
-- NULL = nothing to finalize; Pending -> Processing -> Done | Failed.
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AgentStudioRemoteJobs', N'FinalizeState') IS NULL
    ALTER TABLE dbo.AgentStudioRemoteJobs ADD FinalizeState varchar(20) NULL;
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AgentStudioRemoteJobs', N'FinalizeAttemptAt') IS NULL
    ALTER TABLE dbo.AgentStudioRemoteJobs ADD FinalizeAttemptAt datetime2 NULL;
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AgentStudioRemoteJobs', N'FinalizeError') IS NULL
    ALTER TABLE dbo.AgentStudioRemoteJobs ADD FinalizeError varchar(80) NULL;
GO
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RemoteJobs_Finalize' AND object_id = OBJECT_ID(N'dbo.AgentStudioRemoteJobs'))
    CREATE INDEX IX_RemoteJobs_Finalize ON dbo.AgentStudioRemoteJobs(FinalizeState, FinalizeAttemptAt) WHERE FinalizeState IN ('Pending', 'Processing');
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.AgentStudioRemoteJobMessages', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AgentStudioRemoteJobMessages (
        Id bigint IDENTITY PRIMARY KEY,
        JobId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioRemoteJobs(Id),
        Attempt int NOT NULL,
        Kind varchar(20) NOT NULL,
        Message nvarchar(1000) NOT NULL,
        CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_RemoteJobMessages_Job ON dbo.AgentStudioRemoteJobMessages(JobId, Id);
END;
GO
IF OBJECT_ID(N'dbo.Agent_Secrets', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Agent_Secrets', N'ProviderApiKey_Encrypted') IS NOT NULL
    EXEC(N'UPDATE dbo.Agent_Secrets SET ProviderApiKey_Encrypted = NULL WHERE ProviderApiKey_Encrypted IS NOT NULL;');
