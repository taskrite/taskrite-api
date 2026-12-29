-- People who follow a task without being its assignee. A watcher is notified when someone else comments on the
-- task or moves it to another column. One row per (task, user); watching needs only product access.
-- Additive and idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.TaskWatchers', N'U') IS NULL
    CREATE TABLE dbo.TaskWatchers (
        TaskId int NOT NULL CONSTRAINT FK_TaskWatchers_Task REFERENCES dbo.Tasks (Id),
        UserId int NOT NULL CONSTRAINT FK_TaskWatchers_User REFERENCES dbo.Users (ID),
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_TaskWatchers_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_TaskWatchers PRIMARY KEY (TaskId, UserId)
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskWatchers_UserId' AND object_id = OBJECT_ID(N'dbo.TaskWatchers'))
    CREATE INDEX IX_TaskWatchers_UserId ON dbo.TaskWatchers (UserId);
GO
