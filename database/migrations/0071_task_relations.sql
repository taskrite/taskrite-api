-- "Relates to" links between tasks of one product. Symmetric: each pair is stored once with the smaller task
-- id first, so A relates to B and B relates to A are the same row. Unlike TaskDependencies it blocks nothing,
-- so it never affects OpenBlockerCount or the dependency cycle check.
-- Additive and idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.TaskRelations', N'U') IS NULL
    CREATE TABLE dbo.TaskRelations (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskRelations PRIMARY KEY,
        ProductId int NOT NULL,
        LowTaskId int NOT NULL CONSTRAINT FK_TaskRelations_Low REFERENCES dbo.Tasks (Id),
        HighTaskId int NOT NULL CONSTRAINT FK_TaskRelations_High REFERENCES dbo.Tasks (Id),
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_TaskRelations_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CreatedBy int NULL,
        CONSTRAINT UQ_TaskRelations_Pair UNIQUE (LowTaskId, HighTaskId),
        CONSTRAINT CK_TaskRelations_Ordered CHECK (LowTaskId < HighTaskId)
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskRelations_HighTaskId' AND object_id = OBJECT_ID(N'dbo.TaskRelations'))
    CREATE INDEX IX_TaskRelations_HighTaskId ON dbo.TaskRelations (HighTaskId);
GO
