-- Additive: persisted manual task ordering for the board (within a column) and the backlog/sprint planner.
-- Ordering is presentation state, so it lives outside dbo.Tasks: reordering never bumps a task's
-- ConcurrencyVersion, never needs per-task CAS arming and never conflicts with open task editors.
-- Legacy dbo.Tasks.BacklogOrder stays the fallback for tasks without a rank.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.TaskOrderRanks', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskOrderRanks(
        TaskId int NOT NULL CONSTRAINT FK_TaskOrderRanks_Tasks REFERENCES dbo.Tasks(Id) ON DELETE CASCADE,
        Scope varchar(16) NOT NULL,
        ProductId int NOT NULL,
        [Rank] int NOT NULL,
        UpdatedAt datetime2(7) NOT NULL CONSTRAINT DF_TaskOrderRanks_UpdatedAt DEFAULT(SYSUTCDATETIME()),
        UpdatedBy int NULL,
        CONSTRAINT PK_TaskOrderRanks PRIMARY KEY (TaskId, Scope),
        CONSTRAINT CK_TaskOrderRanks_Scope CHECK (Scope IN ('board', 'backlog')),
        CONSTRAINT CK_TaskOrderRanks_Rank CHECK ([Rank] > 0)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.TaskOrderRanks') AND name = N'IX_TaskOrderRanks_ProductScope')
    CREATE INDEX IX_TaskOrderRanks_ProductScope ON dbo.TaskOrderRanks(ProductId, Scope, [Rank]);
