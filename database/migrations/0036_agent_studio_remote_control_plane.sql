-- Additive control plane only. Never import provider/GitLab secrets or rewrite on-prem data.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.AgentStudioSessions',N'U') IS NULL
CREATE TABLE dbo.AgentStudioSessions (
 Id uniqueidentifier NOT NULL PRIMARY KEY, ProductId int NOT NULL, TaskId int NULL, WorkerId uniqueidentifier NULL,
 CreatedByUserId int NOT NULL, Title nvarchar(240) NOT NULL, Status nvarchar(40) NOT NULL,
 Provider nvarchar(80) NOT NULL, Model nvarchar(150) NOT NULL, RepositoryName nvarchar(512) NULL,
 BaseBranch nvarchar(200) NULL, WorkingBranch nvarchar(200) NULL, WorkMode nvarchar(50) NOT NULL,
 GitActionMode nvarchar(50) NOT NULL, LastEventSequence bigint NOT NULL DEFAULT 0,
 CreatedAt datetime2 NOT NULL, UpdatedAt datetime2 NOT NULL, IsDeleted bit NOT NULL DEFAULT 0
);
IF OBJECT_ID(N'dbo.AgentStudioCommands',N'U') IS NULL
CREATE TABLE dbo.AgentStudioCommands (
 Id uniqueidentifier NOT NULL PRIMARY KEY, SessionId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioSessions(Id),
 Type nvarchar(100) NOT NULL, Status nvarchar(40) NOT NULL, Message nvarchar(max) NOT NULL,
 Provider nvarchar(80) NOT NULL, Model nvarchar(150) NOT NULL, OptionsJson nvarchar(max) NOT NULL DEFAULT N'{}',
 IdempotencyKey nvarchar(160) NOT NULL, WorkerId uniqueidentifier NULL,
 CreatedAt datetime2 NOT NULL, UpdatedAt datetime2 NOT NULL, ClaimedAt datetime2 NULL,
 LeaseExpiresAt datetime2 NULL, CompletedAt datetime2 NULL, ErrorMessage nvarchar(1000) NULL
);
GO
IF OBJECT_ID(N'dbo.AgentStudioRemoteAgents',N'U') IS NULL
CREATE TABLE dbo.AgentStudioRemoteAgents (
 Id uniqueidentifier NOT NULL PRIMARY KEY, ProductId int NOT NULL, AccountId int NOT NULL,
 Name nvarchar(150) NOT NULL, Description nvarchar(1000) NULL, IsEnabled bit NOT NULL DEFAULT 1,
 AllowAnyIp bit NOT NULL DEFAULT 0, MaxConcurrentJobs int NOT NULL DEFAULT 1 CHECK(MaxConcurrentJobs BETWEEN 1 AND 4),
 CreatedByUserId int NOT NULL, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
 UNIQUE(Id,ProductId,AccountId)
);
IF OBJECT_ID(N'dbo.AgentStudioAllowedIps',N'U') IS NULL
CREATE TABLE dbo.AgentStudioAllowedIps (
 AgentId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioRemoteAgents(Id), Prefix nvarchar(64) NOT NULL,
 PRIMARY KEY(AgentId,Prefix)
);
IF OBJECT_ID(N'dbo.AgentStudioRunnerKeys',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.AgentStudioRunnerKeys (
  Id uniqueidentifier NOT NULL PRIMARY KEY, AgentId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioRemoteAgents(Id),
  KeyHash binary(32) NOT NULL, Last4 char(4) NOT NULL, IsEnabled bit NOT NULL DEFAULT 1,
  CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), ExpiresAt datetime2 NULL, RevokedAt datetime2 NULL, LastUsedAt datetime2 NULL,
  UNIQUE(AgentId,Id)
 );
 CREATE UNIQUE INDEX UX_RemoteAgent_LiveKey ON dbo.AgentStudioRunnerKeys(AgentId) WHERE RevokedAt IS NULL;
END;
IF OBJECT_ID(N'dbo.AgentStudioRemoteRunners',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.AgentStudioRemoteRunners (
  Id uniqueidentifier NOT NULL PRIMARY KEY, AgentId uniqueidentifier NOT NULL, KeyId uniqueidentifier NOT NULL,
  PublicKey varbinary(256) NOT NULL, Name nvarchar(100) NOT NULL, Platform nvarchar(40) NOT NULL, Version nvarchar(40) NOT NULL,
  MaxConcurrentJobs int NOT NULL CHECK(MaxConcurrentJobs BETWEEN 1 AND 4), IsEnabled bit NOT NULL DEFAULT 1,
  CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), LastSeenAt datetime2 NULL, LastConnectedIp varchar(45) NULL, RevokedAt datetime2 NULL,
  FOREIGN KEY(AgentId,KeyId) REFERENCES dbo.AgentStudioRunnerKeys(AgentId,Id)
 );
 CREATE UNIQUE INDEX UX_RemoteAgent_ActiveDevice ON dbo.AgentStudioRemoteRunners(AgentId) WHERE RevokedAt IS NULL;
END;
IF OBJECT_ID(N'dbo.AgentStudioRunnerChallenges',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.AgentStudioRunnerChallenges (
  Id uniqueidentifier NOT NULL PRIMARY KEY, AgentId uniqueidentifier NOT NULL, KeyId uniqueidentifier NOT NULL,
  RunnerId uniqueidentifier NOT NULL, PublicKey varbinary(256) NOT NULL, NonceHash binary(32) NOT NULL,
  PayloadHash binary(32) NOT NULL, ExpiresAt datetime2 NOT NULL, ConsumedAt datetime2 NULL,
  FOREIGN KEY(AgentId,KeyId) REFERENCES dbo.AgentStudioRunnerKeys(AgentId,Id)
 );
 CREATE INDEX IX_RemoteChallenges_Expiry ON dbo.AgentStudioRunnerChallenges(ExpiresAt);
END;
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.AgentStudioRemoteJobs (
  Id uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AgentStudioCommands(Id), AgentId uniqueidentifier NOT NULL,
  WorkItemId uniqueidentifier NOT NULL, ProductId int NOT NULL, AccountId int NOT NULL, TaskId int NOT NULL,
  GitLabConfigId int NOT NULL, GitLabProjectId nvarchar(512) NOT NULL, BaseBranch nvarchar(200) NOT NULL,
  RequestId uniqueidentifier NOT NULL, CreatedByUserId int NOT NULL, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  RunnerId uniqueidentifier NULL REFERENCES dbo.AgentStudioRemoteRunners(Id), LeaseId uniqueidentifier NULL,
  Fence bigint NOT NULL DEFAULT 0, Attempt int NOT NULL DEFAULT 0, CancelRequested bit NOT NULL DEFAULT 0,
  Outcome varchar(40) NULL, MergeRequestIid int NULL CHECK(MergeRequestIid > 0),
  FOREIGN KEY(AgentId,ProductId,AccountId) REFERENCES dbo.AgentStudioRemoteAgents(Id,ProductId,AccountId),
  UNIQUE(ProductId,CreatedByUserId,RequestId)
 );
 CREATE INDEX IX_RemoteJobs_Queue ON dbo.AgentStudioRemoteJobs(AgentId,CreatedAt,Id);
 CREATE INDEX IX_RemoteJobs_Task ON dbo.AgentStudioRemoteJobs(ProductId,TaskId,CreatedAt DESC);
END;
IF OBJECT_ID(N'dbo.AgentStudioTaskExecutions',N'U') IS NULL
CREATE TABLE dbo.AgentStudioTaskExecutions (
 TaskId int NOT NULL PRIMARY KEY, CurrentJobId uniqueidentifier NULL REFERENCES dbo.AgentStudioRemoteJobs(Id),
 Fence bigint NOT NULL DEFAULT 0
);
IF OBJECT_ID(N'dbo.AgentStudioJobAttempts',N'U') IS NULL
CREATE TABLE dbo.AgentStudioJobAttempts (
 JobId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioRemoteJobs(Id), Attempt int NOT NULL,
 RunnerId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioRemoteRunners(Id), LeaseId uniqueidentifier NOT NULL,
 Fence bigint NOT NULL, StartedAt datetime2 NOT NULL, EndedAt datetime2 NULL, Status nvarchar(40) NOT NULL,
 PRIMARY KEY(JobId,Attempt)
);
IF OBJECT_ID(N'dbo.AgentStudioRunnerReceipts',N'U') IS NULL
CREATE TABLE dbo.AgentStudioRunnerReceipts (
 RunnerId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioRemoteRunners(Id), RequestId uniqueidentifier NOT NULL,
 PayloadHash binary(32) NOT NULL, JobId uniqueidentifier NULL REFERENCES dbo.AgentStudioRemoteJobs(Id), Fence bigint NULL,
 CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), PRIMARY KEY(RunnerId,RequestId)
);
IF OBJECT_ID(N'dbo.AgentStudioRemoteEvents',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.AgentStudioRemoteEvents (
  Id bigint IDENTITY PRIMARY KEY, AgentId uniqueidentifier NOT NULL REFERENCES dbo.AgentStudioRemoteAgents(Id),
  JobId uniqueidentifier NULL REFERENCES dbo.AgentStudioRemoteJobs(Id), RunnerId uniqueidentifier NULL,
  ProductId int NOT NULL, AccountId int NOT NULL, ActorUserId int NOT NULL,
  EventCode varchar(80) NOT NULL, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
 );
 CREATE INDEX IX_RemoteEvents_Product ON dbo.AgentStudioRemoteEvents(ProductId,Id DESC);
END;
