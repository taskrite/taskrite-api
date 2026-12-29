-- Additive only. User deletes begin durable R2 deletion jobs; no production rows or objects are touched by this migration.
IF OBJECT_ID(N'dbo.CdnObjectDeletionJobs',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CdnObjectDeletionJobs(
        JobId uniqueidentifier NOT NULL CONSTRAINT PK_CdnObjectDeletionJobs PRIMARY KEY,
        FileId int NOT NULL,
        ProductId int NOT NULL,
        AccountId int NULL,
        Module varchar(16) NOT NULL,
        StorageProvider varchar(16) NOT NULL,
        BucketName varchar(63) NOT NULL,
        ObjectReference nvarchar(500) NOT NULL,
        Status varchar(16) NOT NULL CONSTRAINT DF_CdnObjectDeletionJobs_Status DEFAULT 'Pending',
        AttemptCount int NOT NULL CONSTRAINT DF_CdnObjectDeletionJobs_AttemptCount DEFAULT 0,
        NextAttemptAtUtc datetime2(7) NOT NULL CONSTRAINT DF_CdnObjectDeletionJobs_NextAttempt DEFAULT SYSUTCDATETIME(),
        LastAttemptAtUtc datetime2(7) NULL,
        LeaseId uniqueidentifier NULL,
        LeaseUntilUtc datetime2(7) NULL,
        LastErrorCode varchar(64) NULL,
        CreatedAtUtc datetime2(7) NOT NULL CONSTRAINT DF_CdnObjectDeletionJobs_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc datetime2(7) NOT NULL CONSTRAINT DF_CdnObjectDeletionJobs_Updated DEFAULT SYSUTCDATETIME(),
        TerminalAtUtc datetime2(7) NULL,
        CONSTRAINT CK_CdnObjectDeletionJobs_Status CHECK(Status IN ('Pending','Processing','Retry','Completed','Blocked','Failed')),
        CONSTRAINT CK_CdnObjectDeletionJobs_Attempts CHECK(AttemptCount>=0),
        CONSTRAINT CK_CdnObjectDeletionJobs_Provider CHECK(StorageProvider='R2')
    );
    CREATE UNIQUE INDEX UX_CdnObjectDeletionJobs_Bucket_Reference ON dbo.CdnObjectDeletionJobs(BucketName,ObjectReference) WHERE Status IN ('Pending','Processing','Retry');
    CREATE INDEX IX_CdnObjectDeletionJobs_Due ON dbo.CdnObjectDeletionJobs(Status,NextAttemptAtUtc,CreatedAtUtc) INCLUDE(FileId,ProductId,LeaseUntilUtc);
END;
IF OBJECT_ID(N'dbo.CdnObjectDeletionAttempts',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CdnObjectDeletionAttempts(
        AttemptId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_CdnObjectDeletionAttempts PRIMARY KEY,
        JobId uniqueidentifier NOT NULL,
        AttemptNumber int NOT NULL,
        LeaseId uniqueidentifier NOT NULL,
        Outcome varchar(16) NOT NULL,
        ErrorCode varchar(64) NULL,
        StartedAtUtc datetime2(7) NOT NULL,
        FinishedAtUtc datetime2(7) NULL,
        CONSTRAINT FK_CdnObjectDeletionAttempts_Job FOREIGN KEY(JobId) REFERENCES dbo.CdnObjectDeletionJobs(JobId),
        CONSTRAINT UQ_CdnObjectDeletionAttempts_JobAttempt UNIQUE(JobId,AttemptNumber)
    );
    CREATE INDEX IX_CdnObjectDeletionAttempts_Job ON dbo.CdnObjectDeletionAttempts(JobId,AttemptNumber DESC);
END;
IF OBJECT_ID(N'dbo.CdnObjectDeletionLegalHolds',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CdnObjectDeletionLegalHolds(
        HoldId uniqueidentifier NOT NULL CONSTRAINT PK_CdnObjectDeletionLegalHolds PRIMARY KEY,
        ProductId int NOT NULL,
        AccountId int NULL,
        ObjectReference nvarchar(500) NOT NULL,
        ReasonReference nvarchar(200) NOT NULL,
        CreatedBy int NOT NULL,
        CreatedAtUtc datetime2(7) NOT NULL CONSTRAINT DF_CdnObjectDeletionLegalHolds_Created DEFAULT SYSUTCDATETIME(),
        ReleasedBy int NULL,
        ReleasedAtUtc datetime2(7) NULL,
        ReleaseReasonReference nvarchar(200) NULL
    );
    CREATE INDEX IX_CdnObjectDeletionLegalHolds_Reference ON dbo.CdnObjectDeletionLegalHolds(ProductId,AccountId,ObjectReference,ReleasedAtUtc);
END;
