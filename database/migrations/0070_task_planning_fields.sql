-- Business-analysis planning fields for tasks, columns and sprints. Additive only; nothing is dropped or rewritten.
--  * Tasks: work type (story/bug/task/epic), parent epic, acceptance criteria, original and remaining estimate.
--  * TaskDependencies: "BlockingTaskId blocks BlockedTaskId" links inside one product.
--  * ProductColumns: optional WIP limit.
--  * TaskSprints: sprint review and retrospective notes.
-- Existing rows get TaskType 'task' and NULL for every other new column.
-- Idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.Tasks', N'TaskType') IS NULL
    ALTER TABLE dbo.Tasks ADD TaskType nvarchar(20) NOT NULL CONSTRAINT DF_Tasks_TaskType DEFAULT (N'task');
IF COL_LENGTH(N'dbo.Tasks', N'ParentTaskId') IS NULL
    ALTER TABLE dbo.Tasks ADD ParentTaskId int NULL;
IF COL_LENGTH(N'dbo.Tasks', N'AcceptanceCriteria') IS NULL
    ALTER TABLE dbo.Tasks ADD AcceptanceCriteria nvarchar(max) NULL;
IF COL_LENGTH(N'dbo.Tasks', N'OriginalEstimateMinutes') IS NULL
    ALTER TABLE dbo.Tasks ADD OriginalEstimateMinutes int NULL;
IF COL_LENGTH(N'dbo.Tasks', N'RemainingEstimateMinutes') IS NULL
    ALTER TABLE dbo.Tasks ADD RemainingEstimateMinutes int NULL;
IF COL_LENGTH(N'dbo.ProductColumns', N'WipLimit') IS NULL
    ALTER TABLE dbo.ProductColumns ADD WipLimit int NULL;
IF COL_LENGTH(N'dbo.TaskSprints', N'ReviewNotes') IS NULL
    ALTER TABLE dbo.TaskSprints ADD ReviewNotes nvarchar(max) NULL;
IF COL_LENGTH(N'dbo.TaskSprints', N'RetrospectiveNotes') IS NULL
    ALTER TABLE dbo.TaskSprints ADD RetrospectiveNotes nvarchar(max) NULL;
GO
IF OBJECT_ID(N'dbo.CK_Tasks_TaskType', N'C') IS NULL
    ALTER TABLE dbo.Tasks WITH CHECK ADD CONSTRAINT CK_Tasks_TaskType CHECK (TaskType IN (N'story', N'bug', N'task', N'epic'));
IF OBJECT_ID(N'dbo.CK_Tasks_Estimates', N'C') IS NULL
    ALTER TABLE dbo.Tasks WITH CHECK ADD CONSTRAINT CK_Tasks_Estimates
        CHECK ((OriginalEstimateMinutes IS NULL OR OriginalEstimateMinutes >= 0) AND (RemainingEstimateMinutes IS NULL OR RemainingEstimateMinutes >= 0));
IF OBJECT_ID(N'dbo.CK_Tasks_ParentNotSelf', N'C') IS NULL
    ALTER TABLE dbo.Tasks WITH CHECK ADD CONSTRAINT CK_Tasks_ParentNotSelf CHECK (ParentTaskId IS NULL OR ParentTaskId <> Id);
IF OBJECT_ID(N'dbo.FK_Tasks_ParentTask', N'F') IS NULL
    ALTER TABLE dbo.Tasks WITH CHECK ADD CONSTRAINT FK_Tasks_ParentTask FOREIGN KEY (ParentTaskId) REFERENCES dbo.Tasks (Id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Tasks_ParentTaskId' AND object_id = OBJECT_ID(N'dbo.Tasks'))
    CREATE INDEX IX_Tasks_ParentTaskId ON dbo.Tasks (ParentTaskId) WHERE ParentTaskId IS NOT NULL;
IF OBJECT_ID(N'dbo.CK_ProductColumns_WipLimit', N'C') IS NULL
    ALTER TABLE dbo.ProductColumns WITH CHECK ADD CONSTRAINT CK_ProductColumns_WipLimit CHECK (WipLimit IS NULL OR WipLimit > 0);
GO
IF OBJECT_ID(N'dbo.TaskDependencies', N'U') IS NULL
    CREATE TABLE dbo.TaskDependencies (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskDependencies PRIMARY KEY,
        ProductId int NOT NULL,
        BlockingTaskId int NOT NULL CONSTRAINT FK_TaskDependencies_Blocking REFERENCES dbo.Tasks (Id),
        BlockedTaskId int NOT NULL CONSTRAINT FK_TaskDependencies_Blocked REFERENCES dbo.Tasks (Id),
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_TaskDependencies_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CreatedBy int NULL,
        CONSTRAINT UQ_TaskDependencies_Pair UNIQUE (BlockingTaskId, BlockedTaskId),
        CONSTRAINT CK_TaskDependencies_NotSelf CHECK (BlockingTaskId <> BlockedTaskId)
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskDependencies_BlockedTaskId' AND object_id = OBJECT_ID(N'dbo.TaskDependencies'))
    CREATE INDEX IX_TaskDependencies_BlockedTaskId ON dbo.TaskDependencies (BlockedTaskId);
GO
