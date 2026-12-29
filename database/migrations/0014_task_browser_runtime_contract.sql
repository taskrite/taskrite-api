SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'ColumnOrder') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD ColumnOrder INT NOT NULL CONSTRAINT DF_ProductColumns_ColumnOrder DEFAULT (0);
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'Icon') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD Icon NVARCHAR(80) NULL;
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'Color') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD Color NVARCHAR(80) NULL;
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'IsDefault') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD IsDefault BIT NOT NULL CONSTRAINT DF_ProductColumns_IsDefault DEFAULT (0);
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'CreatedAt') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ProductColumns_CreatedAt DEFAULT SYSUTCDATETIME();
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'UpdatedAt') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD UpdatedAt DATETIME2(0) NULL;
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'DeletedAt') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD DeletedAt DATETIME2(0) NULL;
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'DeletedBy') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD DeletedBy NVARCHAR(80) NULL;
END;
GO

IF COL_LENGTH(N'dbo.TaskSprints', N'Goal') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSprints ADD Goal NVARCHAR(MAX) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Agents', N'Code') IS NULL
BEGIN
    ALTER TABLE dbo.Agents ADD Code NVARCHAR(120) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Agents', N'Is_Active') IS NULL
BEGIN
    ALTER TABLE dbo.Agents ADD Is_Active BIT NOT NULL CONSTRAINT DF_Agents_Is_Active DEFAULT (1);
END;
GO

IF OBJECT_ID(N'dbo.TimeEntries', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TimeEntries
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TimeEntries PRIMARY KEY,
        ProductId INT NOT NULL,
        Project NVARCHAR(240) NULL,
        Task NVARCHAR(500) NULL,
        Category NVARCHAR(120) NOT NULL CONSTRAINT DF_TimeEntries_Category DEFAULT (N'development'),
        Hours DECIMAL(9,2) NOT NULL CONSTRAINT DF_TimeEntries_Hours DEFAULT (0),
        [Date] DATE NOT NULL,
        Notes NVARCHAR(MAX) NULL,
        Developer NVARCHAR(240) NULL,
        DeveloperId INT NOT NULL,
        StartTime TIME(0) NULL,
        EndTime TIME(0) NULL,
        CreatedBy INT NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_TimeEntries_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_TimeEntries_IsDeleted DEFAULT (0),
        TaskId INT NULL
    );
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_ProductColumns_Product_Order'
      AND object_id = OBJECT_ID(N'dbo.ProductColumns')
)
BEGIN
    CREATE INDEX IX_ProductColumns_Product_Order
        ON dbo.ProductColumns(ProductId, IsDeleted, ColumnOrder, Id);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TimeEntries_Product_Date'
      AND object_id = OBJECT_ID(N'dbo.TimeEntries')
)
BEGIN
    CREATE INDEX IX_TimeEntries_Product_Date
        ON dbo.TimeEntries(ProductId, IsDeleted, [Date] DESC, StartTime DESC)
        INCLUDE (TaskId, DeveloperId);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TimeEntries_Task'
      AND object_id = OBJECT_ID(N'dbo.TimeEntries')
)
BEGIN
    CREATE INDEX IX_TimeEntries_Task
        ON dbo.TimeEntries(TaskId, IsDeleted, [Date] DESC);
END;
GO
