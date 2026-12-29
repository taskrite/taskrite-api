SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Tasks', N'Description') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD [Description] NVARCHAR(MAX) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'Tags') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD Tags NVARCHAR(MAX) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'AssigneePrincipalId') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD AssigneePrincipalId INT NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'CreatedAt') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_Tasks_CreatedAt DEFAULT SYSUTCDATETIME();
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'UpdatedAt') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD UpdatedAt DATETIME2(0) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'StoryPoints') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD StoryPoints INT NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'BacklogOrder') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD BacklogOrder INT NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'BranchName') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD BranchName NVARCHAR(255) NULL;
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'Status') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD [Status] NVARCHAR(80) NULL;
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'ColumnLabel') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD ColumnLabel NVARCHAR(100) NULL;
END;
GO

IF COL_LENGTH(N'dbo.ProductColumns', N'IsDeleted') IS NULL
BEGIN
    ALTER TABLE dbo.ProductColumns ADD IsDeleted BIT NOT NULL CONSTRAINT DF_ProductColumns_IsDeleted DEFAULT (0);
END;
GO

IF OBJECT_ID(N'dbo.Principals', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Principals
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Principals PRIMARY KEY,
        Principal_Type NVARCHAR(40) NOT NULL,
        User_ID INT NULL,
        Agent_ID INT NULL,
        Display_Name NVARCHAR(240) NULL,
        Is_Deleted BIT NOT NULL CONSTRAINT DF_Principals_Is_Deleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.Agents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Agents
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Agents PRIMARY KEY,
        Product_ID INT NULL,
        [Name] NVARCHAR(240) NOT NULL,
        Is_Deleted BIT NOT NULL CONSTRAINT DF_Agents_Is_Deleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskSprints', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskSprints
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSprints PRIMARY KEY,
        ProductId INT NOT NULL,
        [Name] NVARCHAR(200) NOT NULL,
        [Status] NVARCHAR(40) NOT NULL CONSTRAINT DF_TaskSprints_Status DEFAULT (N'planned'),
        StartDate DATETIME2(0) NULL,
        EndDate DATETIME2(0) NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_TaskSprints_IsDeleted DEFAULT (0),
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_TaskSprints_CreatedAt DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskSprintAssignments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskSprintAssignments
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSprintAssignments PRIMARY KEY,
        TaskId INT NOT NULL,
        SprintId INT NOT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_TaskSprintAssignments_IsDeleted DEFAULT (0),
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_TaskSprintAssignments_CreatedAt DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskComments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskComments
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskComments PRIMARY KEY,
        TaskId INT NOT NULL,
        Principal_ID INT NULL,
        Author NVARCHAR(240) NULL,
        [Text] NVARCHAR(MAX) NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_TaskComments_CreatedAt DEFAULT SYSUTCDATETIME(),
        IsDeleted BIT NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskAttachments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskAttachments
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskAttachments PRIMARY KEY,
        TaskId INT NOT NULL,
        [Name] NVARCHAR(300) NOT NULL,
        [Url] NVARCHAR(1000) NOT NULL,
        Size NVARCHAR(80) NULL,
        UploadedAt DATETIME2(0) NULL
    );
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Tasks_Product_NotDeleted'
      AND object_id = OBJECT_ID(N'dbo.Tasks')
)
BEGIN
    CREATE INDEX IX_Tasks_Product_NotDeleted
        ON dbo.Tasks(ProductId, IsDeleted, Id);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TaskSprintAssignments_Task'
      AND object_id = OBJECT_ID(N'dbo.TaskSprintAssignments')
)
BEGIN
    CREATE INDEX IX_TaskSprintAssignments_Task
        ON dbo.TaskSprintAssignments(TaskId, IsDeleted)
        INCLUDE (SprintId);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TaskComments_Task'
      AND object_id = OBJECT_ID(N'dbo.TaskComments')
)
BEGIN
    CREATE INDEX IX_TaskComments_Task
        ON dbo.TaskComments(TaskId, IsDeleted, CreatedAt);
END;
GO
