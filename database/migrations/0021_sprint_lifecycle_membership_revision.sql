SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Tasks', N'U') IS NULL OR OBJECT_ID(N'dbo.TaskSprints', N'U') IS NULL
    THROW 51021, 'Task or sprint schema missing', 1;
GO

IF COL_LENGTH(N'dbo.Tasks', N'SprintRevision') IS NULL
    ALTER TABLE dbo.Tasks ADD SprintRevision BIGINT NOT NULL
        CONSTRAINT DF_Tasks_SprintRevision DEFAULT (0) WITH VALUES;
GO

IF COL_LENGTH(N'dbo.TaskSprints', N'CapacityPoints') IS NULL
    ALTER TABLE dbo.TaskSprints ADD CapacityPoints INT NULL;
GO

IF EXISTS (
    SELECT 1 FROM dbo.TaskSprints
    WHERE IsDeleted = 0 AND Status = N'active'
    GROUP BY ProductId HAVING COUNT(*) > 1
)
    THROW 51022, 'Multiple active sprints exist; review data before adding index', 1;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.TaskSprints')
               AND name = N'UX_TaskSprints_OneActivePerProduct')
    CREATE UNIQUE INDEX UX_TaskSprints_OneActivePerProduct
        ON dbo.TaskSprints(ProductId)
        WHERE IsDeleted = 0 AND Status = N'active';
GO
